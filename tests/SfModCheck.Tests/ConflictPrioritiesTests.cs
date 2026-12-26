// 0.10.0 item 7 (plan step 8b, second part): xEdit field priorities in `conflict`, on by default, --no-priorities
// for 0.9.1's output. Made-up load orders, as in ConflictTests.
using System.Text.Json;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public partial class ConflictTests
{
    static string Page(Game game, string file) => File.ReadAllText(Path.Combine(game.Dir, "report", file));

    [Fact]
    public void The_benign_and_critical_counts_are_empty_without_priorities()
    {
        var a = new Analysis();
        Assert.Equal("", ConflictCommand.BenignPart(a));
        a.PrioritiesOn = true;
        Assert.Equal("0 benign entries shown apart, ", ConflictCommand.BenignPart(a));
    }
}
