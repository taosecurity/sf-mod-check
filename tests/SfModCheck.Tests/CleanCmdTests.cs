// 0.34.0 B6 part 3: "Clean a mod.cmd" (drop a plugin or a zip on it). It ships in the release zip, is a Windows
// batch file (CRLF, plain ASCII), makes no network call, refuses more than one dropped file, and the release
// workflow's zip list names it (the workflow is a public-only file: a source copy without it skips that check).
using Xunit;

namespace SfModCheck.Tests;

public class CleanCmdTests
{
    static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "packaging", "Clean a mod.cmd"))) dir = dir.Parent;
        return dir?.FullName ?? throw new FileNotFoundException("packaging/Clean a mod.cmd not found above the test folder");
    }

    [Fact]
    public void Cmd_is_crlf_ascii_and_makes_no_network_call()
    {
        var bytes = File.ReadAllBytes(Path.Combine(Root(), "packaging", "Clean a mod.cmd"));
        Assert.All(bytes, b => Assert.True(b == 13 || b == 10 || (b >= 32 && b < 127), "plain ASCII only"));
        var text = System.Text.Encoding.ASCII.GetString(bytes);
        Assert.DoesNotContain("\n", text.Replace("\r\n", ""));   // every line ends CR LF
        foreach (var word in new[] { "curl", "http:", "https:", "powershell", "bitsadmin", "certutil", "wget", "ftp ", "Invoke-" })
            Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sf-mod-check.exe", text);
        Assert.Contains("\" clean \"%~1\"", text.Replace("%EXE%", ""), StringComparison.Ordinal);
        Assert.Contains("if not \"%~2\"==\"\"", text);          // more than one dropped file is refused
        Assert.Contains("only one file", text);
        Assert.Contains("pause", text);                         // an error leaves the window readable
        Assert.Contains("findstr /b /c:\"report: \"", text);
        // code-review round 5: the report path is read back from the exe's output; under the console's OEM code page a
        // letter outside it (a user name like Lukasz with a stroke L) came back as a plain L and the report didn't open.
        // Code page 65001 is set before the exe runs, so both sides use UTF-8.
        var chcp = text.IndexOf("\r\nchcp 65001 >nul\r\n", StringComparison.Ordinal);
        Assert.True(chcp > 0 && chcp < text.IndexOf("\" clean \"%~1\"", StringComparison.Ordinal), "chcp 65001 before the exe runs");
    }

    // 0.34.0 B11 (security-review round 1): Explorer quotes a dropped path only when it has a space, so a
    // downloaded "SomeMod&echo,...&.zip" reaches cmd as `cmd /c ""...\Clean a mod.cmd" C:\...\SomeMod&echo,...&.zip"`.
    // cmd splits at "&" before the batch runs; with "exit /b" the rest of the line ran after the batch. A plain
    // "exit" ends cmd itself, so nothing after the batch runs. The drop is simulated with the same command line.
    [Fact]
    public void Dropped_name_with_ampersand_runs_no_command()
    {
        if (!OperatingSystem.IsWindows()) return;   // a Windows batch file
        var dir = Path.Combine(Path.GetTempPath(), "smc-cmd-drop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var cmd = Path.Combine(dir, "Clean a mod.cmd");
            File.Copy(Path.Combine(Root(), "packaging", "Clean a mod.cmd"), cmd);
            foreach (var withExe in new[] { false, true })
            {
                // Without the exe the batch stops at its first check; with a stand-in exe it reaches "Cannot find".
                if (withExe) File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), Path.Combine(dir, "sf-mod-check.exe"), true);
                var dropped = Path.Combine(dir, "SomeMod&echo,INJECTED-PAYLOAD-RAN&.zip");
                var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
                {
                    Arguments = $"/c \"\"{cmd}\" {dropped}\"",
                    WorkingDirectory = dir,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                using var p = System.Diagnostics.Process.Start(psi)!;
                p.StandardInput.Close();   // "pause" returns at once
                var errTask = p.StandardError.ReadToEndAsync();
                var stdout = p.StandardOutput.ReadToEnd();
                Assert.True(p.WaitForExit(60_000), "the .cmd did not finish");
                var all = stdout + errTask.Result;
                Assert.DoesNotContain("INJECTED-PAYLOAD-RAN", all);
                Assert.Equal(1, p.ExitCode);
                Assert.Contains(withExe ? "Cannot find" : "is not beside this file", stdout);
            }
            // "exit /b" anywhere would let the rest of a split command line run after the batch.
            Assert.DoesNotContain("exit /b", File.ReadAllText(cmd), StringComparison.OrdinalIgnoreCase);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    [Fact]
    public void Release_zip_list_and_sync_name_the_cmd()
    {
        var root = Root();
        var sync = Path.Combine(root, "sync_public.py");   // the private repo only
        if (File.Exists(sync)) Assert.Contains("\"packaging/Clean a mod.cmd\"", File.ReadAllText(sync));
        var ci = Path.Combine(root, ".github", "workflows", "ci.yml");
        if (!File.Exists(ci)) return;   // the workflow lives only in the public repo
        Assert.Contains("\"packaging/Clean a mod.cmd\"", File.ReadAllText(ci));
    }
}
