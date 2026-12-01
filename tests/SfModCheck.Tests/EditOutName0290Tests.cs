// sf-mod-check 0.29.0 (PMTW6 row 17): `edit --out` with a new name warns when the plugin is localized or has
// "<name> - *.ba2" archives beside it, because the game finds both by the plugin's name and the new name loses them.
// A warning, not a refusal: the new file itself is right. No warning when --out keeps the input's name. Every plugin
// and archive here is made up.
using System.Text.Json.Nodes;
using BuildKit;
using Xunit;

namespace SfModCheck.Tests;

public class EditOutName0290Tests
{
    static (int Code, string Stdout, string Stderr) Run(params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var code = EditCommand.Run(args, "9.9.9", "byline", o, e);
        return (code, o.ToString(), e.ToString());
    }

    /// <summary>The World's clean plugin as a full plugin named full.esm, localized when asked.</summary>
    static string Full(World w, bool localized) => w.Patch("full", x =>
    {
        var flags = Bytes.U32(x, 8) & ~Flags.Light;
        Bytes.SetU32(x, 8, localized ? flags | Flags.Localized : flags);
        return x;
    });

    [Fact]
    public void NewName_OnALocalizedPlugin_Warns()
    {
        using var w = new World();
        var input = Full(w, localized: true);
        var outPath = Path.Combine(w.Dir, "full-fixed.esm");
        var (code, stdout, stderr) = Run(input, "--out", outPath, "--set-light", "--data", w.Dir);
        Assert.True(code != 2, stdout + stderr);
        Assert.Contains("WARNING: full.esm is localized", stdout);
        Assert.Contains("Strings\\full_<language>.STRINGS", stdout);
        Assert.Contains("Strings\\full-fixed_<language>.*", stdout);

        var jsonOut = Path.Combine(w.Dir, "full-fixed2.esm");
        var (jcode, json, jerr) = Run(input, "--out", jsonOut, "--set-light", "--data", w.Dir, "--json");
        Assert.True(jcode != 2, json + jerr);
        var warning = Assert.Single(JsonNode.Parse(json)!["warnings"]!.AsArray())!.GetValue<string>();
        Assert.Contains("is localized", warning);
    }

    [Fact]
    public void NewName_WithArchivesBeside_WarnsAndNamesThem()
    {
        using var w = new World();
        var input = Full(w, localized: false);
        File.WriteAllBytes(Path.Combine(w.Dir, "full - Main.ba2"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(w.Dir, "full - Textures.ba2"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(w.Dir, "fullother - Main.ba2"), [1, 2, 3]);   // another plugin's archive
        var outPath = Path.Combine(w.Dir, "full-fixed.esm");
        var (code, stdout, stderr) = Run(input, "--out", outPath, "--set-light", "--data", w.Dir);
        Assert.True(code == 0, stdout + stderr);
        var line = Assert.Single(stdout.Split('\n'), l => l.StartsWith("WARNING: "));
        Assert.Contains("full - Main.ba2, full - Textures.ba2 beside the plugin load only with a plugin named full.esm", line);
        Assert.Contains("\"full-fixed - ...\"", line);
        Assert.DoesNotContain("fullother", line);
        Assert.StartsWith("RESULT: KEPT (3 proofs passed; full-fixed.esm; 1 warning about the new name;", ExeTests.ResultLine(stdout));
    }

    [Fact]
    public void SameName_InAnotherFolder_DoesNotWarn()
    {
        using var w = new World();
        var input = Full(w, localized: true);
        File.WriteAllBytes(Path.Combine(w.Dir, "full - Main.ba2"), [1, 2, 3]);
        var sub = Directory.CreateDirectory(Path.Combine(w.Dir, "fixed")).FullName;
        var (code, json, err) = Run(input, "--out", Path.Combine(sub, "full.esm"), "--set-light", "--data", w.Dir, "--json");
        Assert.True(code != 2, json + err);
        Assert.Empty(JsonNode.Parse(json)!["warnings"]!.AsArray());
        // another extension keeps the name the game looks the files up by
        Assert.Empty(EditProof.NameWarnings(input, "full.esp"));
        Assert.Equal(2, EditProof.NameWarnings(input, "Other.esm").Count);
    }

    [Fact]
    public void NewName_OnAPlainPlugin_DoesNotWarn()
    {
        using var w = new World();
        var input = Full(w, localized: false);
        Assert.Empty(EditProof.NameWarnings(input, "full-fixed.esm"));
    }
}
