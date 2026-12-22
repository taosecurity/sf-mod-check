// Command-line helpers shared by check (Program.cs) and conflict (ConflictCommand.cs); until 0.5.1 each had its own copy.
namespace SfModCheck;

public static class Cli
{
    // Steam's usual Data folder, the default when no --data is given.
    public const string SteamData = @"C:\Program Files (x86)\Steam\steamapps\common\Starfield\Data";

    /// <summary>For the commands that aren't on the option table yet (CommandTable.cs): the value after option a[i] (and
    /// moves i past it); null, after an error naming the option, an example and the usage, when it is missing.
    /// <paramref name="example"/> overrides the shared example, for an option such as --out whose value differs per
    /// command (0.24.0: --out suggested conflict-report for every command).</summary>
    public static string? Value(string[] a, ref int i, string what, string usage, string? example = null)
    {
        if (OptionReader.TakeValue(a, ref i) is { } v) return v;
        OptionReader.Missing(a, i, new Param(a[i], "") { What = what, Example = example ?? Example(a[i]) }).Print(usage);
        return null;
    }

    /// <summary>An example value for an option, for the error messages.</summary>
    public static string Example(string option) => option switch
    {
        "--plugins" => CommonOptions.Plugins.Example,
        "--data" => CommonOptions.Data.Example,
        "--masters-dir" => CommonOptions.MastersDir.Example,
        "--extra-data" => CommonOptions.ExtraData.Example,
        "--mo2" => CommonOptions.Mo2.Example,
        "--type" => "LCTN",
        "--out" => "conflict-report",
        "--max" => "20",
        "--max-memory" => "8",
        "--log" => CommonOptions.Log.Example,
        "--manifest" => "\"C:\\MyPatch\\patch-sources.json\"",
        "--json" => "patch-check.json",
        "--accept" => "script-missing:OtherMod.esm:OtherMod:Toggle",
        "--accept-file" => "known-gaps.txt",
        _ => "<value>",
    };
}
