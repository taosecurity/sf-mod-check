// Options and commands that are on the command table before they work (0.44.0): each is refused in the same words, and none is in a release.
using Xunit;

namespace SfModCheck.Tests;

public class NotBuiltTests
{
    static IEnumerable<string> Marked => CommandTable.All.SelectMany(c => c.NotBuilt ? [c.Name] : c.Options.Where(o => o.NotBuilt).Select(o => $"{c.Name} {o.Name}"));

    /// <summary>The marks are for the time between 0.43.0 and the next version: the commit that sets the version fails here while one is left.</summary>
    [Fact]
    public void No_release_has_an_option_that_isnt_built()
    {
        if (ProgramVersion.Current != "0.43.0") Assert.Empty(Marked);
    }

    [Fact]
    public void Each_one_is_refused_before_anything_is_read() => Assert.All(Marked, words =>
    {
        var all = words.Split(' ');
        var name = all[^1];
        var (code, stdout, stderr) = ExeTests.RunSplit([.. all[..^1], .. all.Length == 1 ? [name, "Old.esm", "New.esm"] : new[] { "No-such.esm", name, "x" }]);
        Assert.Equal(2, code);
        Assert.Contains($"{name} isn't built yet", stderr);
        Assert.Matches("^RESULT: ", Assert.Single(stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries)));
        // the help says so too, and is no refusal
        var help = ExeTests.RunSplit([.. all.Length == 1 ? all : all[..^1], "--help"]);
        Assert.Equal((0, ""), (help.Code, help.Stderr));
        Assert.Contains("not built yet", help.Stdout, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(name, help.Stdout);
    });
}
