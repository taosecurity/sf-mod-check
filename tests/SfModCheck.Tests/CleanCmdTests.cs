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
