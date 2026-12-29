// sf-mod-check commands (0.36.0): the tool's own commands. With --json it prints the PMT command list v1
// (https://taosecurity.github.io/starfield-pmt-guide/appendix/command-list.html) from CommandTable.All, so another
// program can build menus and forms from it; without, one line for each command. It reads no file.
//   sf-mod-check commands [--json]
// Exit 0 = listed, 2 = bad arguments.
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SfModCheck;

public static class CommandsCommand
{
    public const string Usage =
        "usage: sf-mod-check commands [--json]\n" +
        "  Lists sf-mod-check's commands, one line each. It reads no game file and changes nothing.\n" +
        "  --json   print one JSON object with every command, option and exit code, in the PMT command list v1 format,\n" +
        "           for a program that builds menus and forms from it; nothing else goes to standard output\n" +
        "Exit 0 = listed, 2 = could not run (bad arguments).";

    public static readonly CommandSpec Spec = new("commands", "List the tool's commands.")
    {
        Help = "Prints one line for each command. It reads no game file and changes nothing.",
        Options = [new("--json", "Print one JSON object with every command, option and exit code, in the PMT command list v1 format.", Accepts.Switch)],
        Returns = [new(OutputKind.Text, "stdout"), new(OutputKind.Json, "stdout") { With = ["--json"] }],
        ExitCodes = [new(0, ExitResult.Ok, "The commands were listed."), new(2, ExitResult.Failed, "It could not run.")],
    };

    /// <summary>The tool's commands from the command table, one line each.</summary>
    static IEnumerable<string> Lines
    {
        get
        {
            var width = CommandTable.All.Max(c => c.Name.Length);
            return CommandTable.All.Select(c => $"  {c.Name.PadRight(width)}  {c.Summary}");
        }
    }

    /// <summary>The first help page (0.42.0): sf-mod-check --help, and a run with no arguments. The program only prints the two links.</summary>
    public static string FirstPage =>
        "sf-mod-check finds problems in Starfield plugins before you play or release them.\n" +
        "It can also look up records, compare mods, and build fixed copies.\n" +
        "It never changes the plugin you give it. Fixes go into a new file.\n\n" +
        "Start here:   sf-mod-check check MyMod.esm\n\n" +
        "Commands:\n" + string.Join('\n', Lines) + "\n\n" +
        "Help for one command:  sf-mod-check <command> --help\n" +
        "Documentation:         https://github.com/taosecurity/sf-mod-check#readme\n" +
        "Guide with examples:   https://taosecurity.github.io/starfield-pmt-guide/";

    public static int Run(string[] a, string version)
    {
        bool json = false;
        var reader = new OptionReader(Spec);
        reader.Switch("--json", () => json = true);
        reader.Argument(v => new($"commands takes no argument, and got {SafeText.OneLine(v)}. For one command's help, run: sf-mod-check <command> --help"));
        if (reader.Read(a, out var help) is { } problem)
        {
            problem.Print(Usage);
            Console.WriteLine("RESULT: CANNOT LIST (bad arguments; see the message above)");
            return 2;
        }
        if (help) { Console.WriteLine(Usage); return 0; }
        if (json) { Console.WriteLine(Json(CommandTable.All, version)); return 0; }
        foreach (var line in Lines) Console.WriteLine(line);
        Console.WriteLine($"RESULT: LISTED {CommandTable.All.Length} commands (sf-mod-check <command> --help says more about one)");
        return 0;
    }

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>The command list. The default encoder writes every character past ASCII as \uXXXX, so the text is UTF-8
    /// whatever the console's code page is.</summary>
    public static string Json(IEnumerable<CommandSpec> commands, string version) => new JsonObject
    {
        ["format"] = "pmt-command-list",
        ["formatVersion"] = 1,
        ["tool"] = "sf-mod-check",
        ["toolVersion"] = version,
        ["commands"] = Array(commands, Command),
    }.ToJsonString(Indented);

    static JsonObject Command(CommandSpec c)
    {
        var o = new JsonObject { ["name"] = c.Name, ["summary"] = c.Summary };
        if (c.Help != null) o["help"] = c.Help;
        if (c.Arguments.Length > 0) o["arguments"] = Array(c.Arguments, Value);
        if (c.Options.Length > 0) o["options"] = Array(c.Options, Value);
        if (c.OneOf.Length > 0) o["oneOf"] = Array(c.OneOf, Strings);
        o["writes"] = Name(c.Writes);
        if (c.WritesTo != null) o["writesTo"] = c.WritesTo;
        if (c.Preview != null) o["preview"] = new JsonObject { ["option"] = c.Preview.Option, ["writes"] = Name(c.Preview.Writes) };
        o["returns"] = Array(c.Returns, Returned);
        o["exitCodes"] = Array(c.ExitCodes, e => new JsonObject { ["code"] = e.Code, ["result"] = Name(e.Result), ["meaning"] = e.Meaning });
        return o;
    }

    static JsonObject Value(Param p)
    {
        var o = new JsonObject { ["name"] = p.Name, ["accepts"] = Array(p.Accepts, t => JsonValue.Create(Name(t))), ["help"] = p.Help };
        if (p.Required) o["required"] = true;
        if (p.Repeatable) o["repeatable"] = true;
        if (p.Default != null) o["default"] = p.Default;
        if (p.ValueName != null) o["valueName"] = p.ValueName;
        if (p.Separator != null) o["separator"] = p.Separator.ToString();
        if (p.Output) o["output"] = true;
        if (p.BelongsTo != null) o["belongsTo"] = p.BelongsTo;
        if (p.Needs.Length > 0) o["needs"] = Strings(p.Needs);
        if (p.Excludes.Length > 0) o["excludes"] = Strings(p.Excludes);
        if (p.RecordTypes.Length > 0) o["recordTypes"] = Strings(p.RecordTypes);
        if (p.Extensions.Length > 0) o["extensions"] = Strings(p.Extensions);
        if (p.Minimum != null) o["minimum"] = p.Minimum;
        if (p.Maximum != null) o["maximum"] = p.Maximum;
        if (p.Choices.Length > 0) o["choices"] = Array(p.Choices, c =>
        {
            var choice = new JsonObject { ["value"] = c.Value };
            if (c.Help != null) choice["help"] = c.Help;
            return choice;
        });
        if (p.Parts.Length > 0) o["parts"] = Array(p.Parts, Value);
        return o;
    }

    static JsonObject Returned(CommandOutput r)
    {
        var o = new JsonObject { ["kind"] = Name(r.Kind), ["where"] = r.Where };
        if (r.With.Length > 0) o["with"] = Strings(r.With);
        if (r.File != null) o["file"] = r.File;
        if (r.Records != null) o["records"] = r.Records;
        return o;
    }

    /// <summary>LoadOrder becomes "load-order", as the format spells it.</summary>
    static string Name(Enum value) => JsonNamingPolicy.KebabCaseLower.ConvertName(value.ToString());

    static JsonArray Strings(string[] values) => Array(values, v => JsonValue.Create(v));

    static JsonArray Array<T>(IEnumerable<T> items, Func<T, JsonNode?> node) => new(items.Select(node).ToArray());
}
