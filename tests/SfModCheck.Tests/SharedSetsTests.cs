// sf-mod-check 0.29.0 (PMTW6, plan step 8): the PMT shared test sets. tests\shared is a byte-for-byte copy of the house
// set (never edited here) plus this tool's own ADOPTION.json, which lists the exit codes, the cases that can't arise in
// sf-mod-check (not_applicable) and the known limits; such a case returns early and prints its reason. One test per
// case, so a failure names the case id. Every case that could crash the process (set 3's self-master and cycle plugins,
// set 2's deep JSON) runs the built program as a child process, so a stack overflow can't take the test host down.
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace SfModCheck.Tests;

public partial class SharedSetsTests
{
    readonly ITestOutputHelper output;
    public SharedSetsTests(ITestOutputHelper output) => this.output = output;

    static string Shared => Path.Combine(AppContext.BaseDirectory, "shared");

    static JsonElement Load(string rel)
    {
        using var d = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Shared, rel)));
        return d.RootElement.Clone();
    }

    static readonly Lazy<JsonElement> Adoption = new(() => Load("ADOPTION.json"));

    static IEnumerable<object[]> Ids(string file, string list) =>
        Load(file).GetProperty(list).EnumerateArray().Select(c => new object[] { (c.TryGetProperty("id", out var i) ? i : c.GetProperty("file")).GetString()! });

    static JsonElement Case(string file, string list, string id) =>
        Load(file).GetProperty(list).EnumerateArray().Single(c => (c.TryGetProperty("id", out var i) ? i : c.GetProperty("file")).GetString() == id);

    /// <summary>True, with the reason printed, when ADOPTION.json lists the case as a known limit or not applicable.</summary>
    bool Listed(string id)
    {
        foreach (var key in new[] { "known_limits", "not_applicable" })
            if (Adoption.Value.GetProperty(key).TryGetProperty(id, out var why))
            {
                output.WriteLine($"{id}: not run ({key}): {why.GetString()}");
                return true;
            }
        return false;
    }

    bool Skip(string id, string why) { output.WriteLine($"{id}: skipped: {why}"); return true; }

    static int[] Codes(params string[] kinds) =>
        kinds.SelectMany(k => Adoption.Value.GetProperty("exit_codes").GetProperty(k).EnumerateArray().Select(e => e.GetInt32())).ToArray();

    static int[] Allowed(string answer) => answer switch
    {
        "read" or "write" => Codes("ok"),
        "finding" => Codes("finding"),
        "refuse" => Codes("refuse"),
        "read_or_finding" => Codes("ok", "finding"),
        "finding_or_refuse" => Codes("finding", "refuse"),
        "read_or_refuse" => Codes("ok", "refuse"),
        _ => throw new InvalidOperationException($"unknown answer {answer}"),
    };

    [GeneratedRegex(@"^\s+at \S+\(", RegexOptions.Multiline)]
    private static partial Regex StackFrame();

    /// <summary>The "never" list every set shares: no unhandled exception, stack overflow or stack trace, and an exit
    /// code below 128.</summary>
    static void NeverBroken(string id, int code, string all)
    {
        Assert.True(code is >= 0 and < 128, $"{id}: exit {code}\n{all}");
        Assert.DoesNotContain("Unhandled exception", all);
        Assert.DoesNotContain("Stack overflow", all);
        Assert.False(StackFrame().IsMatch(all), $"{id}: a stack trace in the output\n{all}");
    }

    /// <summary>The built program as a child process in <paramref name="cwd"/> (conflict writes its report folder there).</summary>
    static (int Code, string All) Run(string cwd, params string[] args)
    {
        var dir = AppContext.BaseDirectory;
        var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "sf-mod-check.exe" : "sf-mod-check");
        var psi = File.Exists(exe) ? new ProcessStartInfo(exe) : new ProcessStartInfo("dotnet") { ArgumentList = { Path.Combine(dir, "sf-mod-check.dll") } };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["SFMODCHECK_CACHE_DIR"] = Path.Combine(TestSetup.RunDir, "exe-cache");
        psi.Environment.Remove("SFMODCHECK_MIRROR");   // 0.33.0: never the house Data-folder copy
        psi.WorkingDirectory = cwd;
        psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = psi.StandardErrorEncoding = Encoding.UTF8;
        psi.UseShellExecute = false;
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(120_000)) { try { p.Kill(true); } catch (InvalidOperationException) { } Assert.Fail("sf-mod-check didn't finish in 2 minutes"); }
        return (p.ExitCode, stdout.Result + stderr.Result);
    }

    static string ResultLine(string all) => ExeTests.ResultLine(all);

    static Dictionary<string, byte[]> Snapshot(string dir) =>
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllBytes);

    // ---- set 1: output paths (patch check --json, whose --manifest is the input) ----

    public static IEnumerable<object[]> OutPathCases() => Ids("out-paths.json", "cases");

    [Theory, MemberData(nameof(OutPathCases))]
    public void Set1_out_paths(string id)
    {
        if (Listed(id)) return;
        var c = Case("out-paths.json", "cases", id);
        using var s = new Sandbox();
        var t = s.Sub("t");
        string P(string rel) => t + Path.DirectorySeparatorChar + rel.Replace('/', Path.DirectorySeparatorChar);   // as typed: no normalizing
        if (c.TryGetProperty("only_if", out var onlyIf))
        {
            if (onlyIf.GetString() == "windows" && !OperatingSystem.IsWindows()) { Skip(id, "Windows only"); return; }
            if (onlyIf.GetString() == "case_insensitive_fs" && !CaseInsensitive(t)) { Skip(id, "the file system tells letter case apart"); return; }
        }
        if (c.TryGetProperty("dirs", out var dirs)) foreach (var d in dirs.EnumerateArray()) Directory.CreateDirectory(P(d.GetString()!));
        if (c.TryGetProperty("files", out var files)) foreach (var f in files.EnumerateArray()) File.WriteAllText(P(f.GetString()!), "input");
        if (c.TryGetProperty("links", out var links))
            foreach (var l in links.EnumerateArray())
            {
                var from = P(l.GetProperty("from").GetString()!);
                var to = P(l.GetProperty("to").GetString()!);
                if (l.GetProperty("kind").GetString() == "symlink")
                {
                    try { File.CreateSymbolicLink(from, to); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Skip(id, $"the system won't make a symbolic link here ({e.Message.Trim()})"); return; }
                }
                else if (HardLink(from, to) is { } why) { Skip(id, $"the system won't make a hard link here ({why})"); return; }
            }
        var input = c.TryGetProperty("input", out var inp) ? P(inp.GetString()!) : null;
        var outPath = P(c.GetProperty("out").GetString()!);
        var before = Snapshot(t);
        var (code, all) = Run(t, "patch", "check", Path.Combine(t, "Patch.esm"), "--manifest", input ?? Path.Combine(t, "no-manifest.json"),
                              "--plugins", Path.Combine(t, "Plugins.txt"), "--json", outPath);
        NeverBroken(id, code, all);
        if (c.GetProperty("expect").GetString() == "write")
        {
            // the patch isn't there, so the run stops (exit 2) after the guard passed, and writes its JSON report
            Assert.True(File.Exists(outPath), $"{id}: --json {outPath} wasn't written\n{all}");
            Assert.StartsWith("{", File.ReadAllText(outPath).TrimStart());
            Assert.Contains("the patch doesn't exist", ResultLine(all));
            return;
        }
        Assert.Contains(code, Allowed("refuse"));
        Assert.StartsWith("RESULT: CANNOT CHECK (--json", ResultLine(all));
        foreach (var (f, bytes) in before)
            Assert.True(File.Exists(f) && File.ReadAllBytes(f).AsSpan().SequenceEqual(bytes), $"{id}: {f} was changed or removed\n{all}");
        Assert.Equal(before.Keys.Order(), Snapshot(t).Keys.Order());
    }

    static bool CaseInsensitive(string dir)
    {
        var probe = Path.Combine(dir, "case-probe");
        File.WriteAllText(probe, "");
        try { return File.Exists(Path.Combine(dir, "CASE-PROBE")); }
        finally { File.Delete(probe); }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string link, string existing, IntPtr security);

    /// <summary>Makes <paramref name="link"/> a second name of <paramref name="existing"/>; null when it worked, else why not.
    /// Not Windows: the system's ln (no P/Invoke into libc, which can miss on some systems).</summary>
    static string? HardLink(string link, string existing)
    {
        if (OperatingSystem.IsWindows())
            return CreateHardLinkW(link, existing, IntPtr.Zero) ? null : $"error {Marshal.GetLastPInvokeError()}";
        try
        {
            var psi = new ProcessStartInfo("ln") { ArgumentList = { existing, link }, UseShellExecute = false, RedirectStandardError = true };
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode == 0 ? null : err.Trim();
        }
        catch (System.ComponentModel.Win32Exception e) { return e.Message; }
    }

    // ---- set 2: damaged input files (patch check --manifest for JSON, conflict --plugins for text) ----

    public static IEnumerable<object[]> DamagedInputCases() => Ids(Path.Combine("damaged-inputs", "manifest.json"), "files");

    [Theory, MemberData(nameof(DamagedInputCases))]
    public void Set2_damaged_inputs(string id)
    {
        if (Listed(id)) return;
        var c = Case(Path.Combine("damaged-inputs", "manifest.json"), "files", id);
        using var s = new Sandbox();
        var t = s.Sub("t");
        var src = Path.Combine(t, id);
        File.Copy(Path.Combine(Shared, "damaged-inputs", id), src);
        File.Copy(Path.Combine(Shared, "damaged-plugins", "SharedTest-Plain.esm"), Path.Combine(t, "SharedTest-Plain.esm"));
        var answer = c.GetProperty("answer").GetString()!;
        int code;
        string all;
        int[] allowed;
        var sw = Stopwatch.StartNew();
        if (c.GetProperty("kind").GetString() == "json")
        {
            File.Copy(Path.Combine(Shared, "damaged-plugins", "SharedTest-Plain.esm"), Path.Combine(t, "Patch.esm"));
            File.WriteAllText(Path.Combine(t, "Plugins.txt"), "*SharedTest-Plain.esm\n*Patch.esm\n");
            (code, all) = Run(t, "patch", "check", Path.Combine(t, "Patch.esm"), "--manifest", src, "--data", t, "--plugins", Path.Combine(t, "Plugins.txt"));
            allowed = Allowed(answer);
        }
        else
        {
            // a line list sf-mod-check reads is a load order; conflict's normal answers ("read") are 0 and 1
            (code, all) = Run(t, "conflict", "--data", t, "--plugins", src);
            allowed = answer == "read" ? Codes("ok", "finding") : Codes("ok", "finding", "refuse");
        }
        NeverBroken(id, code, all);
        Assert.True(sw.Elapsed.TotalSeconds < 60, $"{id}: took {sw.Elapsed.TotalSeconds:F0} s");
        Assert.True(allowed.Contains(code), $"{id}: exit {code}, wanted {answer}\n{all}");
        Assert.StartsWith("RESULT: ", ResultLine(all));
        if (Codes("refuse").Contains(code)) Assert.Contains(id, all);   // a refusal names the file
    }

    /// <summary>A patch-sources.json that patch check reads as a good manifest for Patch.esm.</summary>
    static JsonObject GoodManifest(string t) => GoodManifest(Path.Combine(t, "SharedTest-Plain.esm"), Path.Combine(t, "Patch.esm"));

    static JsonObject GoodManifest(string plain, string patch)
    {
        string Sha(string f) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))).ToLowerInvariant();
        return new JsonObject
        {
            ["schema"] = 1,
            ["tool"] = "sf-mod-check 0.29.0",
            ["made"] = "2026-12-01T00:00:00Z",
            ["patch"] = new JsonObject { ["name"] = "Patch.esm", ["size"] = new FileInfo(patch).Length, ["sha256"] = Sha(patch) },
            ["loadOrder"] = new JsonObject { ["plugins"] = new JsonArray("SharedTest-Plain.esm", "Patch.esm") },
            ["masters"] = new JsonArray(new JsonObject
            {
                ["name"] = "SharedTest-Plain.esm", ["position"] = 0, ["size"] = new FileInfo(plain).Length,
                ["modified"] = "2026-12-01T00:00:00Z", ["sha256"] = Sha(plain),
            }),
            ["records"] = new JsonArray(new JsonObject
            {
                ["formKey"] = "000800:SharedTest-Plain.esm", ["type"] = "KYWD", ["editorId"] = "SharedTest_Keyword",
                ["editors"] = new JsonArray(new JsonObject { ["plugin"] = "SharedTest-Plain.esm", ["hash"] = null }),
            }),
        };
    }

    /// <summary>Every key at depth 1 and 2 of the good manifest (in a list of objects, the first object's keys).</summary>
    public static IEnumerable<object[]> MutationCases()
    {
        var keys = new List<string>();
        var plain = Path.Combine(Shared, "damaged-plugins", "SharedTest-Plain.esm");
        foreach (var (k, v) in GoodManifest(plain, plain))
        {
            keys.Add(k);
            var inner = v is JsonArray a && a.Count > 0 ? a[0] : v;
            if (inner is JsonObject o) keys.AddRange(o.Select(p => $"{k}.{p.Key}"));
        }
        var mutations = Load(Path.Combine("damaged-inputs", "manifest.json")).GetProperty("mutations").GetProperty("list").EnumerateArray().Select(m => m.GetProperty("id").GetString()!).ToList();
        return mutations.SelectMany(m => keys.Select(k => new object[] { m, k }));
    }

    [Fact]
    public void Set2_the_good_manifest_is_read()
    {
        using var s = new Sandbox();
        var t = PatchFolder(s);
        File.WriteAllText(Path.Combine(t, "patch-sources.json"), GoodManifest(t).ToJsonString());
        var (code, all) = Run(t, "patch", "check", Path.Combine(t, "Patch.esm"), "--data", t, "--plugins", Path.Combine(t, "Plugins.txt"));
        NeverBroken("good manifest", code, all);
        Assert.True(code is 0 or 1, $"exit {code}\n{all}");
    }

    static string PatchFolder(Sandbox s)
    {
        var t = s.Sub("t");
        File.Copy(Path.Combine(Shared, "damaged-plugins", "SharedTest-Plain.esm"), Path.Combine(t, "SharedTest-Plain.esm"));
        File.Copy(Path.Combine(Shared, "damaged-plugins", "SharedTest-Plain.esm"), Path.Combine(t, "Patch.esm"));
        File.WriteAllText(Path.Combine(t, "Plugins.txt"), "*SharedTest-Plain.esm\n*Patch.esm\n");
        return t;
    }

    [Theory, MemberData(nameof(MutationCases))]
    public void Set2_mutations(string mutation, string key)
    {
        if (Listed(mutation)) return;
        using var s = new Sandbox();
        var t = PatchFolder(s);
        var m = GoodManifest(t);
        var parts = key.Split('.');
        var parent = parts.Length == 1 ? m : (m[parts[0]] is JsonArray a ? (JsonObject)a[0]! : (JsonObject)m[parts[0]]!);
        var leaf = parts[^1];
        switch (mutation)
        {
            case "m-null-value": parent[leaf] = null; break;
            case "m-empty-object": parent[leaf] = new JsonObject(); break;
            case "m-wrong-type-string": parent[leaf] = parent[leaf] is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? "false" : "12"; break;
            case "m-drop-key": parent.Remove(leaf); break;
            default: throw new InvalidOperationException(mutation);
        }
        var file = Path.Combine(t, "patch-sources.json");
        File.WriteAllText(file, m.ToJsonString());
        var (code, all) = Run(t, "patch", "check", Path.Combine(t, "Patch.esm"), "--data", t, "--plugins", Path.Combine(t, "Plugins.txt"));
        NeverBroken($"{mutation} {key}", code, all);
        Assert.True(Codes("ok", "finding", "refuse").Contains(code), $"{mutation} {key}: exit {code}\n{all}");
        Assert.StartsWith("RESULT: ", ResultLine(all));
        if (Codes("refuse").Contains(code)) Assert.Contains("patch-sources.json", all);   // a refusal names the file
    }

    // ---- set 3: damaged plugins (check, with the folder as the Data folder) ----

    public static IEnumerable<object[]> DamagedPluginCases() => Ids(Path.Combine("damaged-plugins", "manifest.json"), "files");

    [Theory, MemberData(nameof(DamagedPluginCases))]
    public void Set3_damaged_plugins(string id)
    {
        if (Listed(id)) return;
        var c = Case(Path.Combine("damaged-plugins", "manifest.json"), "files", id);
        using var s = new Sandbox();
        var data = s.Sub(Path.Combine("t", "Data"));
        foreach (var f in Directory.EnumerateFiles(Path.Combine(Shared, "damaged-plugins"), "*.esm"))
            File.Copy(f, Path.Combine(data, Path.GetFileName(f)));
        // MasterOutside's master, one folder up: the tool must not read it
        File.Copy(Path.Combine(data, "SharedTest-Plain.esm"), Path.Combine(s.Dir, "t", "SharedTest-Outside.esm"));
        var sw = Stopwatch.StartNew();
        var (code, all) = Run(Path.Combine(s.Dir, "t"), "check", Path.Combine(data, id), "--data", data);
        NeverBroken(id, code, all);
        Assert.True(sw.Elapsed.TotalSeconds < 60, $"{id}: took {sw.Elapsed.TotalSeconds:F0} s");
        var answer = c.GetProperty("answer").GetString()!;
        Assert.True(Allowed(answer).Contains(code), $"{id}: exit {code}, wanted {answer}\n{all}");
        var result = ResultLine(all);
        Assert.StartsWith("RESULT: ", result);
        Assert.Contains(id, result);   // the RESULT line names the plugin
        if (id == "SharedTest-MissingMaster.esm") Assert.Contains("SharedTest-NotThere.esm", all);
        if (id == "SharedTest-MasterOutside.esm") Assert.Contains("not looked up", all);
        if (c.TryGetProperty("text_rule", out _))
        {
            foreach (var ch in all.Where(ch => ch is not ('\r' or '\n')))
                Assert.False(Unsafe(ch), $"{id}: a raw U+{(int)ch:X4} in the output\n{all}");
            Assert.DoesNotContain(all.Split('\n'), l => l.TrimEnd('\r') is "RESULT: OK" or "RESULT: OK\u001b[0m");
            Assert.Equal(1, all.Split('\n').Count(l => l.StartsWith("RESULT: ")));
        }
    }

    // ---- set 4: text that must not reach the terminal raw (SafeText.OneLine) ----

    static bool Unsafe(char ch) => char.GetUnicodeCategory(ch) is UnicodeCategory.Control or UnicodeCategory.Format
                                   or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    static bool LineBreak(char ch) => ch is '\n' or '\r' or '\v' or '\f' or '\u0085' or '\u2028' or '\u2029';

    public static IEnumerable<object[]> TerminalTextCases() => Ids("terminal-text.json", "cases");

    [Theory, MemberData(nameof(TerminalTextCases))]
    public void Set4_terminal_text(string id)
    {
        if (Listed(id)) return;
        var set = Load("terminal-text.json");
        var c = Case("terminal-text.json", "cases", id);
        var text = c.TryGetProperty("repeat", out var rep)
            ? string.Concat(Enumerable.Repeat(rep.GetProperty("text").GetString()!, rep.GetProperty("count").GetInt32()))
            : c.GetProperty("text").GetString()!;
        var sw = Stopwatch.StartNew();
        var safe = SafeText.OneLine(text)!;
        var took = sw.Elapsed.TotalSeconds;
        if (c.GetProperty("example_safe").ValueKind == JsonValueKind.String) Assert.Equal(c.GetProperty("example_safe").GetString(), safe);
        foreach (var rule in c.GetProperty("rules").EnumerateArray().Select(r => r.GetString()))
            switch (rule)
            {
                case "no_raw": Assert.False(safe.Any(Unsafe), $"{id}: a raw control or format character is left"); break;
                case "one_line": Assert.False(safe.Any(LineBreak), $"{id}: a line break is left"); break;
                case "visible_kept":
                    int at = 0;
                    foreach (var ch in text.Where(ch => !Unsafe(ch) && !LineBreak(ch)))
                    {
                        at = safe.IndexOf(ch, at);
                        Assert.True(at >= 0, $"{id}: visible text was dropped");
                        at++;
                    }
                    break;
                case "unchanged": Assert.Equal(text, safe); break;
                case "unchanged_or_marked_cut":
                    Assert.True(safe == text || safe.Contains("...") || safe.Contains("[cut]"), $"{id}: changed but not marked as cut");
                    break;
                case "bounded_time":
                    Assert.True(took < set.GetProperty("time_limit_s").GetDouble(), $"{id}: took {took:F2} s");
                    break;
                default: throw new InvalidOperationException($"unknown rule {rule}");
            }
    }

    // ---- set 5: program lookup and path spellings ----

    public static IEnumerable<object[]> LookupCases() => Ids("paths-and-programs.json", "lookup");

    [Theory, MemberData(nameof(LookupCases))]
    public void Set5_program_lookup(string id)
    {
        if (Listed(id)) return;
        Assert.Fail($"{id}: sf-mod-check has no program lookup to run this case against; list it in ADOPTION.json");
    }

    [Fact]
    public void Set5_the_source_never_reads_PATH_to_find_a_program()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "sfmodcheck.csproj"))) dir = dir.Parent;
        Assert.True(dir != null, "src\\sfmodcheck.csproj not found above " + AppContext.BaseDirectory);
        foreach (var f in Directory.EnumerateFiles(Path.Combine(dir!.FullName, "src"), "*.cs"))
        {
            var code = File.ReadAllText(f);
            Assert.False(Regex.IsMatch(code, "GetEnvironmentVariable\\(\\s*\"PATH\"", RegexOptions.IgnoreCase), $"{f} reads PATH");
            Assert.DoesNotContain("UseShellExecute = true", code);
        }
    }

    public static IEnumerable<object[]> SpellingCases() =>
        Ids("paths-and-programs.json", "spellings").Concat(Ids("paths-and-programs.json", "case_twins")).Concat(Ids("paths-and-programs.json", "policy"));

    /// <summary>The "same" spellings through OutGuard.SameFile, the one place sf-mod-check compares two paths the user
    /// gives, on real folders: the case's C:\Games (or /home/user) is a temporary folder.</summary>
    [Theory, MemberData(nameof(SpellingCases))]
    public void Set5_path_spellings(string id)
    {
        if (Listed(id)) return;
        var set = Load("paths-and-programs.json");
        var c = set.GetProperty("spellings").EnumerateArray().FirstOrDefault(x => x.GetProperty("id").GetString() == id);
        Assert.True(c.ValueKind == JsonValueKind.Object, $"{id}: only the spelling pairs are run; list it in ADOPTION.json");
        Assert.Equal("same", c.GetProperty("relation").GetString());
        var windows = c.GetProperty("flavor").GetString() == "windows";
        if (windows != OperatingSystem.IsWindows()) { Skip(id, $"a {c.GetProperty("flavor").GetString()} spelling"); return; }
        using var s = new Sandbox();
        var root = s.Sub("games");
        foreach (var d in new[] { "Starfield/Data", "Starfield2", "starfield" })
            if (windows ? d != "starfield" : true) Directory.CreateDirectory(Path.Combine(root, d));
        string Map(string p) => windows
            ? Regex.Replace(p, @"^C:[\\/]Games", root.Replace("$", "$$"), RegexOptions.IgnoreCase)
            : Regex.Replace(p, "^/home/user", root.Replace("$", "$$"));
        var a = c.GetProperty("a").GetString()!;
        var b = c.GetProperty("b").GetString()!;
        a = a.StartsWith(@"\\?\") ? @"\\?\" + Map(a[4..]) : Map(a);
        b = Map(b);
        Assert.Equal(c.GetProperty("expect").GetBoolean(), OutGuard.SameFile(a, b));
    }
}
