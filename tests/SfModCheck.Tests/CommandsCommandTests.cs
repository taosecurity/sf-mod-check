// commands --json (0.36.0; CommandsCommand.cs): the output passes the PMT command list schema, and the table, the help
// texts and the list name the same commands and options. command-list.schema.json beside this file is a copy of the one
// at https://taosecurity.github.io/starfield-pmt-guide/appendix/command-list.schema.json; copy it again when that
// changes, and never edit it here.
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace SfModCheck.Tests;

public class CommandsCommandTests
{
    static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement;

    static List<string> Problems(string json) =>
        new SmallJsonSchema(Element(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "command-list.schema.json")))).Problems(Element(json));

    static string TableJson() => CommandsCommand.Json(CommandTable.All, "1.2.3");

    [Fact]
    public void The_list_passes_the_schema_and_nothing_else_is_printed()
    {
        var (code, stdout, stderr) = ExeTests.RunSplit("commands", "--json");
        Assert.Equal(0, code);
        Assert.Equal("", stderr);
        Assert.Empty(Problems(stdout));   // one JSON object, or the parser throws
        Assert.DoesNotContain("null", Regex.Replace(stdout, "\"[^\"]*\"", ""));
        Assert.All(stdout, ch => Assert.True(ch < 0x80, "ASCII is UTF-8 in every code page"));
        Assert.Equal(CommandTable.All.Select(c => c.Name), Element(stdout).GetProperty("commands").EnumerateArray().Select(c => c.GetProperty("name").GetString()));
    }

    [Fact]
    public void ToolVersion_is_the_version_the_tool_prints()
    {
        var (_, stdout, _) = ExeTests.RunSplit("commands", "--json");
        var (_, version, _) = ExeTests.RunSplit("--version");
        Assert.StartsWith($"sf-mod-check {Element(stdout).GetProperty("toolVersion").GetString()} by ", version);
    }

    /// <summary>Each changes the list in one way the schema refuses, so the checker is known to look.</summary>
    [Theory]
    [InlineData("a required field is gone", "has no summary")]
    [InlineData("a null", "is Null, not string")]
    [InlineData("a misspelt field of a command", "has an unknown field sumary")]
    [InlineData("a misspelt field of an option", "has an unknown field requierd")]
    [InlineData("an unknown type", "is none of")]
    [InlineData("a switch with a default", "not allowed here")]
    [InlineData("an option without dashes", "doesn't match")]
    [InlineData("choices without a choice", "not allowed here")]
    [InlineData("another format version", "is 2, not 1")]
    public void The_schema_refuses_a_broken_list(string change, string problem)
    {
        var list = JsonNode.Parse(TableJson())!;
        var check = list["commands"]!.AsArray().Single(c => (string?)c!["name"] == "check")!.AsObject();
        JsonObject Option(string name) => check["options"]!.AsArray().Single(o => (string?)o!["name"] == name)!.AsObject();
        switch (change)
        {
            case "a required field is gone": check.Remove("summary"); break;
            case "a null": check["help"] = null; break;
            case "a misspelt field of a command": check["sumary"] = "x"; break;
            case "a misspelt field of an option": Option("--max")["requierd"] = true; break;
            case "an unknown type": Option("--max")["accepts"] = new JsonArray("whole-number"); break;
            case "a switch with a default": Option("--quiet")["default"] = "on"; break;
            case "an option without dashes": Option("--max")["name"] = "max"; break;
            case "choices without a choice": Option("--max")["choices"] = new JsonArray(new JsonObject { ["value"] = "1" }); break;
            case "another format version": list["formatVersion"] = 2; break;
        }
        Assert.Contains(Problems(list.ToJsonString()), p => p.Contains(problem));
    }

    [Fact]
    public void Every_field_of_the_table_reaches_the_list()
    {
        var spec = new CommandSpec("sample one", "A made-up command.")
        {
            Help = "More.",
            Arguments = [new("input", "The input.", Accepts.Plugin, Accepts.LoadOrder, Accepts.Mo2Folder) { Required = true, Repeatable = true, Extensions = [".esm"] }],
            Options =
            [
                new("--out", "The output.", Accepts.Folder) { Output = true, ValueName = "new folder" },
                new("--kind", "The kind.", Accepts.Choice) { Default = "a", Choices = [new("a", "The first."), new("b")] },
                new("--types", "The types.", Accepts.RecordType) { Separator = ',', Needs = ["--kind"], Excludes = ["--try"] },
                new("--near", "A place.", Accepts.Group) { Parts = [new("world", "The world.", Accepts.Record) { RecordTypes = ["WRLD"] }, new("x", "X.", Accepts.Number) { Minimum = 0.5, Maximum = 9 }] },
                new("--name", "The name.", Accepts.Text) { BelongsTo = "--near" },
                new("--try", "Only try.", Accepts.Switch),
            ],
            OneOf = [["--kind", "--near"]],
            Writes = WriteKind.Folder,
            WritesTo = "--out",
            Preview = new("--try", WriteKind.Nothing),
            Returns = [new(OutputKind.Html, "--out") { File = "r.html" }, new(OutputKind.Json, "stdout") { With = ["--try"], Records = "a.b" }],
            ExitCodes = [new(0, ExitResult.Ok, "Done."), new(1, ExitResult.Attention, "Look.")],
        };
        var json = CommandsCommand.Json([spec], "1.2.3");
        Assert.Empty(Problems(json));
        var want = """
            {"format":"pmt-command-list","formatVersion":1,"tool":"sf-mod-check","toolVersion":"1.2.3","commands":[{
              "name":"sample one","summary":"A made-up command.","help":"More.",
              "arguments":[{"name":"input","accepts":["plugin","load-order","mo2-folder"],"help":"The input.","required":true,"repeatable":true,"extensions":[".esm"]}],
              "options":[
                {"name":"--out","accepts":["folder"],"help":"The output.","valueName":"new folder","output":true},
                {"name":"--kind","accepts":["choice"],"help":"The kind.","default":"a","choices":[{"value":"a","help":"The first."},{"value":"b"}]},
                {"name":"--types","accepts":["record-type"],"help":"The types.","separator":",","needs":["--kind"],"excludes":["--try"]},
                {"name":"--near","accepts":["group"],"help":"A place.","parts":[
                  {"name":"world","accepts":["record"],"help":"The world.","recordTypes":["WRLD"]},
                  {"name":"x","accepts":["number"],"help":"X.","minimum":0.5,"maximum":9}]},
                {"name":"--name","accepts":["text"],"help":"The name.","belongsTo":"--near"},
                {"name":"--try","accepts":["switch"],"help":"Only try."}],
              "oneOf":[["--kind","--near"]],"writes":"folder","writesTo":"--out","preview":{"option":"--try","writes":"nothing"},
              "returns":[{"kind":"html","where":"--out","file":"r.html"},{"kind":"json","where":"stdout","with":["--try"],"records":"a.b"}],
              "exitCodes":[{"code":0,"result":"ok","meaning":"Done."},{"code":1,"result":"attention","meaning":"Look."}]}]}
            """;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(want), JsonNode.Parse(json)), json);
    }

    /// <summary>The options a help text names. --help isn't in the list: every tool has it.</summary>
    static IEnumerable<string> OptionsIn(string text) => Regex.Matches(text, @"(?<![\w-])--[a-z][a-z0-9-]*").Select(m => m.Value).Where(o => o != "--help").Distinct().Order(StringComparer.Ordinal);

    /// <summary>The first page (0.42.0): --help prints it on stdout; a run with no arguments prints it on stderr and still ends with 2.</summary>
    [Fact]
    public void The_first_help_page_names_every_command_and_where_the_documents_are()
    {
        var (code, page, stderr) = ExeTests.RunSplit("--help");
        page = page.ReplaceLineEndings("\n");
        Assert.Equal((0, "", CommandsCommand.FirstPage), (code, stderr, page.TrimEnd('\n')));
        Assert.StartsWith("sf-mod-check finds problems in Starfield plugins before you play or release them.\n" +
            "It can also look up records, compare mods, and build fixed copies.\n" +
            "It never changes the plugin you give it. Fixes go into a new file.\n\n" +
            "Start here:   sf-mod-check check MyMod.esm\n\nCommands:\n  check           Check one or more plugins for errors.\n", page);
        var listed = page.Split("Commands:\n")[1].Split("\n\n")[0].Split('\n');
        Assert.Equal(CommandTable.All.Select(c => (c.Name, c.Summary)), listed.Select(l => (l[2..16].TrimEnd(), l[18..])));
        Assert.EndsWith("Help for one command:  sf-mod-check <command> --help\n" +
            "Documentation:         https://github.com/taosecurity/sf-mod-check#readme\n" +
            "Guide with examples:   https://taosecurity.github.io/starfield-pmt-guide/\n", page);
        Assert.Equal(page, ExeTests.RunSplit("-h").Stdout.ReplaceLineEndings("\n"));

        var none = ExeTests.RunSplit();
        Assert.Equal((2, "RESULT: CANNOT CHECK (bad arguments; see the message above)"), (none.Code, none.Stdout.Trim()));
        Assert.StartsWith(page, none.Stderr.ReplaceLineEndings("\n"));
    }

    /// <summary>check --help is a page of its own (0.42.0), with an entry for each option. conflict's options were on the old first page too; its own page names them all.</summary>
    [Fact]
    public void Checks_help_page_has_an_entry_for_each_option()
    {
        var (code, page, stderr) = ExeTests.RunSplit("check", "--help");
        Assert.Equal((0, "", CheckCli.Usage), (code, stderr, page.ReplaceLineEndings("\n").TrimEnd('\n')));
        Assert.StartsWith("usage: sf-mod-check check <plugin>... ", page);
        static IEnumerable<string> Names(CommandSpec c) => c.Options.Select(o => o.Name).Order(StringComparer.Ordinal);
        Assert.Equal(Names(CheckCli.Spec), Regex.Matches(page, "(?m)^  (--[a-z-]+) ").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal));
        Assert.Equal(Names(CheckCli.Spec), OptionsIn(page.Split("\n  Checks")[0]));
        Assert.Equal(Names(ConflictCommand.Spec), OptionsIn(ConflictCommand.Usage));
        // every way to use recipe and localize is on their pages
        Assert.Equal(Names(RecipeCommand.Spec), OptionsIn(RecipeCommand.Usage).Intersect(Names(RecipeCommand.Spec)));
        Assert.Equal(Names(LocalizeCommand.Spec), OptionsIn(LocalizeCommand.Usage).Intersect(Names(LocalizeCommand.Spec)));
        // a run with no plugin, and one with a wrong option, print it too
        Assert.StartsWith("usage: sf-mod-check check <plugin>... ", ExeTests.RunSplit("check").Stderr);
        Assert.Contains("usage: sf-mod-check check <plugin>... ", ExeTests.RunSplit("--nope").Stderr);
    }

    /// <summary>Where edit's help says which options one goes with, it names each of them and no other.</summary>
    [Fact]
    public void Edits_help_names_the_options_that_one_goes_with()
    {
        var edits = EditCommand.Spec.Options.Where(o => o.Excludes.Length > 0 || o.Name is HeaderEdit.SetAuthor or HeaderEdit.SetDescription).ToList();   // those two go with every other option
        var told = Regex.Split(EditCommand.Usage.Replace("\n                 ", " "), "\n(?=  --)").Select(text => (Option: text.Trim().Split(' ')[0], With: Regex.Match(text, "one run (it goes |each of the two goes )?only with ([^.]*)\\.").Groups[2].Value))
            .Where(t => t.With != "").ToList();
        Assert.Equal(["--clear-esm", "--import-text", "--rebuild-onam", "--make-partial", "--persistent", "--unlink-injected", "--preview"], told.Select(t => t.Option));
        Assert.All(told, t =>
        {
            // the text of --preview speaks of --set, --add-to and --remove-from, which go with it
            var those = t.Option == "--preview" ? [.. BulkEdit.Options, t.Option] : new[] { t.Option };
            var its = edits.Single(o => o.Name == those[0]);
            Assert.Equal(edits.Select(o => o.Name).Except(its.Excludes).Except(those).Order(StringComparer.Ordinal), OptionsIn(t.With));
        });
    }

    [Fact]
    public void Without_json_it_prints_one_line_for_each_command()
    {
        var (code, stdout, stderr) = ExeTests.RunSplit("commands");
        Assert.Equal((0, ""), (code, stderr));
        var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(CommandTable.All.Length + 1, lines.Length);
        Assert.All(CommandTable.All.Zip(lines), p => Assert.Matches($"^{p.First.Name} +{Regex.Escape(p.First.Summary)}$", p.Second));
        Assert.StartsWith($"RESULT: LISTED {CommandTable.All.Length} commands", lines[^1]);
    }

    [Theory]
    [InlineData("commands takes no argument, and got find", "commands", "find")]
    [InlineData("unknown option --jsn", "commands", "--jsn")]
    public void A_wrong_argument_is_refused(string message, params string[] args)
    {
        var (code, stdout, stderr) = ExeTests.RunSplit(args);
        Assert.Equal(2, code);
        Assert.Contains(message, stderr);
        Assert.Equal("RESULT: CANNOT LIST (bad arguments; see the message above)", stdout.Trim());
    }
}
