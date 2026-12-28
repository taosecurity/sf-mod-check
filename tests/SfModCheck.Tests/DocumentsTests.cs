// The reader of the document test (Documents.cs) on a made-up document and command table. ExeTests.Every_option_is_in_the_usage_readme_and_agents
// runs it on README.md and AGENTS.md.
using Xunit;

namespace SfModCheck.Tests;

public class DocumentsTests
{
    static Param Switch(string name) => new(name, "", Accepts.Switch);

    static CommandSpec Command(string name, int[] exits, params string[] options) =>
        new(name, "") { Options = [.. options.Select(Switch)], ExitCodes = [.. exits.Select(e => new CommandExit(e, ExitResult.Ok, $"Meaning {e}."))] };

    static readonly CommandSpec[] Commands =
    [
        Command("paint", [0, 1, 2], "--color", "--coats", "--dry-run", "--quiet", "--log"),
        Command("box open", [0, 2], "--force", "--quiet", "--log"),
        Command("list", [0], "--json"),
    ];

    static readonly string Good = """
        # Tool

        Install it with `dotnet tool install --global sf-mod-check`. `--version` prints the version.

        ## Paint a wall: `sf-mod-check paint`

            sf-mod-check paint <wall> [--color <name>]
                                      [--coats <n>]

        It takes
        `--dry-run` too. `box open --force` opens the box first. Exit 0 = painted, 1 = "not dry (yet)"; 2 = couldn't run (no wall; 1 try).

            sf-mod-check paint north --color red
            RESULT: exit 7, 8 coats, --gloss

        ## Tasks

        1. Open a box:

               sf-mod-check box open small

        2. List what is there: `list --json`.

                sf-mod-check list

            Exit codes: 0 = listed. Exit codes of `box open`: 0 = open, 2 = stuck. Later text, 5 words.

        ## Shared

        | Option | Commands that take it |
        |---|---|
        | `--quiet`, `--log` | every command but `list` |
        """.ReplaceLineEndings("\n");

    static List<string> Problems(string old, string now)
    {
        Assert.True(old.Length == 0 || Good.Contains(old), old);
        return Documents.Problems("DOC.md", old.Length == 0 ? Good : Good.Replace(old, now), Commands, exitCodes: true);
    }

    [Fact]
    public void A_document_that_names_everything_has_no_problem() => Assert.Empty(Problems("", ""));

    /// <summary>Each change to the good document gives this one problem.</summary>
    [Theory]
    // an option that is left out, of each form
    [InlineData("[--coats <n>]", "", "DOC.md doesn't name --coats of paint. Put it on a command line of paint, or in code as `paint --coats`")]
    [InlineData("`--dry-run` too", "--dry-run too", "DOC.md doesn't name --dry-run of paint. Put it on a command line of paint, or in code as `paint --dry-run`")]
    [InlineData("`box open --force`", "`--force`", "DOC.md doesn't name --force of box open. Put it on a command line of box open, or in code as `box open --force`")]
    // one that no command has, or that another command has
    [InlineData("[--coats <n>]", "[--coats <n>] [--gloss]", "DOC.md names --gloss, which no command has: sf-mod-check paint <wall> [--color <name>] [--coats <n>] [--gloss]")]
    [InlineData("`--dry-run` too", "`--dry-run` and `--gloss` too", "DOC.md names --gloss, which no command has: --gloss")]
    [InlineData("open small", "open small --color", "DOC.md gives box open the option --color, which it doesn't have: sf-mod-check box open small --color")]
    [InlineData("`list --json`", "`list --json` and `list --quiet`", "DOC.md gives list the option --quiet, which it doesn't have: list --quiet")]
    // commands
    [InlineData("        sf-mod-check list\n", "", "DOC.md has no command line of list: a line of a code block that starts with \"sf-mod-check list\"",
        "DOC.md doesn't name exit code 0 of list (Meaning 0.) Write \"Exit codes of `list`: 0 = ...\"")]
    [InlineData("open small", "open small\n       sf-mod-check polish small", "DOC.md runs polish, which isn't a command: sf-mod-check polish small")]
    // exit codes
    [InlineData(", 2 = stuck", "", "DOC.md doesn't name exit code 2 of box open (Meaning 2.) Write \"Exit codes of `box open`: 0 = ..., 2 = ...\"")]
    [InlineData("0 = listed", "0 = listed, 3 = tired", "DOC.md gives list the exit code 3, which it doesn't have: Exit codes: 0 = listed, 3 = tired")]
    // the table
    [InlineData("every command but `list`", "`paint`", "DOC.md: box open takes --quiet, unlike the row of --quiet under \"| Option | Commands that take it |\"",
        "DOC.md: box open takes --log, unlike the row of --log under \"| Option | Commands that take it |\"",
        "DOC.md doesn't name --quiet of box open. Put it on a command line of box open, or in code as `box open --quiet`",
        "DOC.md doesn't name --log of box open. Put it on a command line of box open, or in code as `box open --log`")]
    [InlineData("| `--quiet`, `--log` | every command but `list`", "| `--quiet`, `--log`, `--json` | every command but `list`", "DOC.md: paint doesn't take --json, unlike the row of --json under \"| Option | Commands that take it |\"",
        "DOC.md: box open doesn't take --json, unlike the row of --json under \"| Option | Commands that take it |\"", "DOC.md: list takes --json, unlike the row of --json under \"| Option | Commands that take it |\"")]
    [InlineData("every command but `list`", "every command but `list` and `polish`", "DOC.md: polish isn't a command, in the row | `--quiet`, `--log` | every command but `list` and `polish` |")]
    public void A_difference_is_told(string old, string now, params string[] problems) => Assert.Equal(problems, Problems(old, now));

    /// <summary>Words that aren't read stop the test, so that a row can't seem to say what it doesn't.</summary>
    [Fact]
    public void A_row_in_other_words_is_told() => Assert.Contains("DOC.md: \"most commands\" isn't read in the row | `--quiet`, `--log` | most commands |", Problems("every command but `list`", "most commands"));

    /// <summary>What names nothing: plain words, a text in quotes on a command line, the option in another command's part.</summary>
    [Theory]
    [InlineData("`--dry-run` too", "`paint \"a --dry-run\"` too")]
    [InlineData("It takes\n`--dry-run` too", "\n\n## More\n\n- **paint is wet:** `--dry-run` too")]
    [InlineData("`--dry-run` too", "\n\n1. A task:\n\n       sf-mod-check box open\n\n   `--dry-run` too")]
    public void Other_forms_dont_count(string old, string now) => Assert.Contains(Problems(old, now), p => p.StartsWith("DOC.md doesn't name --dry-run of paint"));

    /// <summary>A part is about the command its bold words name.</summary>
    [Theory]
    [InlineData("- **`list`:** it has `--json`.")]
    [InlineData("- **list output:** it has `--json`.")]
    [InlineData("- **Output (`list`):** it has `--json`.")]
    public void Bold_words_name_the_command(string part) => Assert.Empty(Problems("`list --json`.", "\n\n" + part + "\n\n3. More:\n"));

    [Theory]
    [InlineData("- **Exit codes (`list`):** 0 = listed.")]
    [InlineData("- **list exit codes:** 0 = listed.")]
    [InlineData("- **`list`:** ends with exit code 0.")]
    public void Exit_codes_are_read_after_bold_words(string part) => Assert.Empty(Problems("Exit codes: 0 = listed.", "\n\n" + part + "\n\n3. More."));
}
