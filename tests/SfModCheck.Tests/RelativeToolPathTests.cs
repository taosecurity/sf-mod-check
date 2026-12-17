// 0.35.0 bug hunt (2026-12-17): release --dmmdeps and triage --manalyze start their program in a scratch or work
// folder. A bare file name (`--dmmdeps dmmdeps-fat.exe` typed in the folder that holds it) or a relative path with
// forward slashes passed the "file exists" check but failed to start ("The system cannot find the file specified").
// RunDmmDeps and RunProcess now make the path full first. A copy of a small system program (whoami on Windows, true
// elsewhere) stands in for the tool: it only has to start. The current folder is moved to the copy's folder for the
// test (the assembly runs one test at a time, TestSetup.cs), so the relative path is found only from there, as on the
// command line. Before the fix the four start tests failed on Windows. Also: DMMDeps's "can't be read" PROBLEM named
// v0.4.3.
using SfModCheck;
using Xunit;

namespace SfModCheck.Tests;

public class RelativeToolPathTests
{
    // a folder with a space in its name made the current folder, holding a copy of a small program (bare: given by its
    // file name alone) or a subfolder holding it (given as "sub folder/name.exe"); the old current folder comes back
    sealed class ToolCopy : IDisposable
    {
        readonly string oldCwd = Environment.CurrentDirectory;
        public readonly string Dir = Directory.CreateTempSubdirectory("sf-mod-check reltool ").FullName;
        public readonly string Work;
        public ToolCopy() => Work = Directory.CreateDirectory(Path.Combine(Dir, "work")).FullName;
        public string Copy(bool bare)
        {
            var src = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "whoami.exe") : "/bin/true";
            var rel = bare ? "made-up-tool.exe" : "made up tools/made-up-tool.exe";
            var full = Path.Combine(Dir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.Copy(src, full);
            Environment.CurrentDirectory = Dir;
            return rel;
        }
        public void Dispose()
        {
            Environment.CurrentDirectory = oldCwd;
            try { Directory.Delete(Dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RunDmmDeps_starts_a_tool_given_by_a_relative_path(bool bare)
    {
        using var t = new ToolCopy();
        var exe = t.Copy(bare);
        var why = ReleaseNeeds.RunDmmDeps(exe, Path.Combine(t.Work, "MadeUp.esm"), t.Work, Path.Combine(t.Work, "scratch"), null);
        // the stand-in may exit with an error (it doesn't know DMMDeps's arguments); it must have started
        Assert.True(why == null || !why.StartsWith("DMMDeps could not be started", StringComparison.Ordinal), why);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RunProcess_starts_a_tool_given_by_a_relative_path(bool bare)
    {
        using var t = new ToolCopy();
        var exe = t.Copy(bare);
        var (_, _, _, timedOut) = TriageBinaries.RunProcess(exe, [], t.Work, TimeSpan.FromSeconds(60));   // threw before
        Assert.False(timedOut);
    }

    [Fact]
    public void A_dmmdeps_path_that_cannot_be_read_names_the_v0_4_4_build()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var pkg = s.Sub("RnUnread");
        ReleaseNeedsTests.Write(pkg, "RnUnread.esm", (_, _) => { });
        var folder = s.Sub("dmmdeps-fat.exe");   // a folder, not a file: it can't be read as one
        var f = ReleaseNeeds.Run(ReleaseNeedsTests.Context(s, pkg, data, o => o.DmmDeps = folder)).ToList();
        var d = Assert.Single(f, x => x.Rule == "dmmdeps");
        Assert.Equal(Level.Problem, d.Level);
        Assert.Contains("can't be read", d.Text);
        Assert.Contains("the reviewed v0.4.4 dmmdeps-fat.exe", d.Text);
    }
}
