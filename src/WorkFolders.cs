// The temporary folders sf-mod-check works in (0.40.0): sf-mod-check-, a word for the work, and a random part. Each is removed
// when the run ends, so one that is still there is what a stopped run left. The code that makes them and kept-files, which
// removes those, take the words from the one list here: kept-files must know every name the code makes, and no other, because
// an output folder of the user's own can have a name that starts the same (sf-mod-check-patch-output).
using System.Text.RegularExpressions;

namespace SfModCheck;

static class WorkFolders
{
    internal static readonly string[] Words =
        ["clean", "copy", "diff", "edit", "flags", "forbidden", "input", "patch", "read", "release", "spec-check", "triage", "view"];

    /// <summary>The name of a work folder without its random part.</summary>
    internal static string Front(string word) =>
        Words.Contains(word) ? $"sf-mod-check-{word}-" : throw new ArgumentException($"{word} isn't in WorkFolders.Words, so kept-files wouldn't find its folder", nameof(word));

    /// <summary>Makes a new work folder and gives its path.</summary>
    internal static string New(string word) => Directory.CreateTempSubdirectory(Front(word)).FullName;

    /// <summary>Whether a folder has a name that Front starts. The random part is 12 or 32 hex digits, or what .NET adds: 8.3 characters
    /// on Windows, and 6 elsewhere (at least one is a digit or a capital letter: six small letters could be the user's own word).</summary>
    internal static bool IsName(string name) => Name.IsMatch(name);

    static readonly Regex Name = new($"^sf-mod-check-({string.Join('|', Words)})-([0-9a-f]{{12}}|[0-9a-f]{{32}}|"
        + (OperatingSystem.IsWindows() ? @"[0-9a-z]{8}\.[0-9a-z]{3}" : "(?=.*[0-9A-Z])[0-9A-Za-z]{6}") + @")\z", RegexOptions.CultureInvariant);
}
