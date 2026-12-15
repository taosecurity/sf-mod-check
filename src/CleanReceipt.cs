// `sf-mod-check clean` (0.34.0), plan step B6 part 2: the receipt. Beside each kept plugin, `<plugin>.clean.json`
// records the input's and the output's SHA-256, the tool's version, the date and the fixes' counts. A later run on that
// kept copy reads it: "already cleaned by sf-mod-check <version> on <date>" when the copy is still byte for byte what
// was written, "the mod changed since: clean again" when the receipt is there and the plugin no longer matches it.
// A receipt only ever says what a run did; nothing trusts it for safety (every run still proves its own output).
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace SfModCheck;

public static class CleanReceipt
{
    public const string Suffix = ".clean.json";

    public static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>Writes the receipt beside the kept plugin; null when written, else why not (the run goes on).</summary>
    internal static string? Write(CleanCommand.PluginRun r, string version, DateTime when)
    {
        if (r.KeptAt == null || r.InputSha256 == null) return "nothing kept";
        try
        {
            var receipt = new
            {
                tool = "sf-mod-check",
                version,
                plugin = r.Name,
                date = when.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                inputSha256 = r.InputSha256,
                outputSha256 = Sha256(File.ReadAllBytes(r.KeptAt)),
                fixes = new
                {
                    itmsRemoved = r.Itm?.Removed.Count ?? 0,
                    refsUndeleted = r.Udr?.Undeleted.Count ?? 0,
                    deletedRecordsRestored = r.Restore?.Restored.Count ?? 0,
                    nearItmsRemoved = r.Noise?.Removed.Count ?? 0,
                    mastersDropped = r.Masters?.Dropped.Count ?? 0,
                    headerFixed = r.Header?.Changed ?? false,
                },
            };
            File.WriteAllText(r.KeptAt + Suffix, JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true }) + "\n", new System.Text.UTF8Encoding(false));
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return SafeText.OneLine(e.Message);
        }
    }

    /// <summary>What a receipt beside <paramref name="plugin"/> says about it, given the plugin's SHA-256: Already (the
    /// plugin is the output the receipt names; Message says by which version and when), Changed (a receipt sits beside
    /// it, but the plugin is neither its output nor its input) or None (no receipt; a receipt for this very plugin as
    /// an input, such as a copy of the original beside it, is nothing new; an unreadable receipt is ignored).</summary>
    internal static (string Kind, string? Message) Check(string plugin, string sha)
    {
        var file = plugin + Suffix;
        if (!File.Exists(file)) return ("None", null);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            string? Get(string n) => root.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var (inSha, outSha) = (Get("inputSha256"), Get("outputSha256"));
            if (outSha == null || inSha == null) return ("None", null);
            if (string.Equals(outSha, sha, StringComparison.OrdinalIgnoreCase))
                return ("Already", $"already cleaned by sf-mod-check {SafeText.OneLine(Get("version") ?? "?")} on {SafeText.OneLine(Get("date") ?? "an unknown date")}");
            if (string.Equals(inSha, sha, StringComparison.OrdinalIgnoreCase)) return ("None", null);
            return ("Changed", "the mod changed since: clean again");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return ("None", null); }
    }
}
