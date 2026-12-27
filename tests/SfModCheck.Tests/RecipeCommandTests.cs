// 0.39.0: `recipe` runs a text file of edit and copy commands into a new folder, and --check says what has changed since.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Starfield;
using Xunit;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class RecipeCommandTests
{
    /// <summary>A folder with a mod, a list of its records, and a recipe with these lines.</summary>
    static (Game Game, string Recipe, string Out) Made(params string[] lines)
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(4);
            b.Mod.MiscItems.AddNew("M_Sword").Value = 3;
            b.Top<MiscItem>("B_Misc").Value = 7;
        });
        File.WriteAllText(Path.Combine(game.Dir, "records.txt"), $"{Id(game, "M_Sword")}:Mod.esm\n");
        var recipe = Path.Combine(game.Dir, "my recipe.txt");
        File.WriteAllLines(recipe, lines);
        return (game, recipe, Path.Combine(game.Dir, "build"));
    }

    static string Id(Game game, string edid) => (CopyCommandTests.Record(Path.Combine(game.Data, "Mod.esm"), edid).FormId & 0xFFFFFF).ToString("X6");

    static (int Code, string Stdout, string Stderr) Run(params string[] args)
    {
        using StringWriter stdout = new(), stderr = new();
        return (RecipeCommand.Run(args, "1.2.3", "", stdout, stderr), stdout.ToString(), stderr.ToString().TrimStart());
    }

    static readonly string[] Two =
    [
        "# two files, the second made from the first", "",
        "copy Data/Mod.esm --records-from records.txt --data Data --as-new --prefix New_ --out Sword.esm",
        "  edit Sword.esm --out \"Sword-light.esm\" --set-light --masters-dir Data --rename-editorids New_=Two_",
    ];

    /// <summary>The built program, with paths that count from the recipe's folder and not from the current one. The files are
    /// those of the same two commands by hand, so nothing of one line is left for the next.</summary>
    [Fact]
    public void The_files_are_those_of_the_same_commands_by_hand()
    {
        var (game, recipe, output) = Made(Two);
        using var _ = game;
        var log = Path.Combine(game.Dir, "log.txt");
        var (code, stdout, stderr) = ExeTests.RunSplit("recipe", recipe, "--out", output, "--log", log);
        Assert.True(code == 0, stdout + stderr);
        Assert.StartsWith("RESULT: KEPT (2 new files in build, made from 2 input files; ", Assert.Single(stdout.Split('\n'), l => l.StartsWith("RESULT: ")));
        Assert.Equal(["recipe-sources.json", "Sword-light.esm", "Sword.esm"], Directory.GetFiles(output).Select(f => Path.GetFileName(f)!).Order(StringComparer.OrdinalIgnoreCase));

        var hand = game.Sub("hand");
        Assert.Equal(0, ExeTests.RunSplit("copy", Path.Combine(game.Data, "Mod.esm"), "--records-from", Path.Combine(game.Dir, "records.txt"), "--data", game.Data, "--as-new", "--prefix", "New_", "--out", Path.Combine(hand, "Sword.esm")).Code);
        Assert.Equal(0, ExeTests.RunSplit("edit", Path.Combine(hand, "Sword.esm"), "--out", Path.Combine(hand, "Sword-light.esm"), "--set-light", "--masters-dir", game.Data, "--rename-editorids", "New_=Two_").Code);
        Assert.All(new[] { "Sword.esm", "Sword-light.esm" }, f => Assert.Equal(File.ReadAllBytes(Path.Combine(hand, f)), File.ReadAllBytes(Path.Combine(output, f))));

        // one log, to the end: a line's command doesn't close it
        var logged = File.ReadAllText(log);
        Assert.Matches(@"(?s)recipe: line 3: copy.*copy: kept.*recipe: line 4: edit.*edit: kept.*recipe: kept", logged);
    }

    /// <summary>Second.esm has First.esm as a master, and the folder the line names, with --masters-dir or as the donor's own, has an old
    /// First.esm that nobody can read. The one the recipe made counts.</summary>
    [Theory]
    [InlineData("edit Second.esm --set-light --masters-dir mods")]
    [InlineData("copy Second.esm --record New_M_Sword --masters-dir mods")]
    [InlineData("copy mods/Mod.esm --record B_Misc --into Second.esm")]
    public void A_master_that_an_earlier_line_made_comes_before_an_old_one(string line)
    {
        var (game, recipe, output) = Made("copy Data/Mod.esm --record M_Sword --data Data --as-new --prefix New_ --out First.esm",
            "copy First.esm --record New_M_Sword --data Data --out Second.esm", line + " --data Data --out Third.esm");
        using var _ = game;
        File.WriteAllText(Path.Combine(game.Sub("mods"), "First.esm"), "an old file");
        File.Copy(Path.Combine(game.Data, "Mod.esm"), Path.Combine(game.Dir, "mods", "Mod.esm"));
        var (code, stdout, stderr) = Run(recipe, "--out", output);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("First.esm", GameData.HeaderMasters(Path.Combine(output, "Third.esm")));
    }

    /// <summary>Only a line that reads both is refused: one name can't mean two files on it.</summary>
    [Theory]
    [InlineData("copy Data/Mod.esm --record M_Sword --into Patch.esm --out Final.esm", false)]
    [InlineData("copy Mod.esm --record New_Sword --into Patch.esm --out Final.esm", true)]
    [InlineData("copy Data/Mod.esm --record M_Sword --out Final.esm", true)]
    public void A_line_cant_read_an_earlier_lines_file_and_another_of_a_new_files_name(string line, bool taken)
    {
        var (game, recipe, output) = Made("edit Data/Mod.esm --rename-editorids M_=New_ --out Mod.esm", "copy Data/Mod.esm --record B_Misc --out Patch.esm", line);
        using var _ = game;
        if (taken) { Assert.Equal(3, Recipe.Read(recipe, output).Lines.Count); return; }
        var (code, stdout, stderr) = Run(recipe, "--out", output);
        Assert.Equal((2, "RESULT: REFUSED (line 3: Data/Mod.esm has the name of the file that line 1 makes, and this line reads new files too, so the name would mean two plugins)"), (code, stdout.TrimEnd()));
        Assert.Contains("Give line 1's --out another name.", stderr);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Check_names_what_has_changed_and_nothing_else()
    {
        var (game, recipe, output) = Made(Two);
        using var _ = game;
        Assert.Equal(0, Run(recipe, "--out", output).Code);
        var files = Directory.GetFiles(output).ToDictionary(f => f, File.ReadAllBytes);
        // the file has the paths as the lines have them, so it names no folder of this PC
        Assert.DoesNotContain(Path.GetFileName(game.Dir), File.ReadAllText(Path.Combine(output, RecipeSources.FileName)));

        var same = Run(recipe, "--check", output);
        Assert.Equal((0, "RESULT: UP TO DATE (the recipe and its 2 input files are unchanged)"), (same.Code, ExeTests.ResultLine(same.Stdout)));
        var (mod, records) = (Path.Combine(game.Data, "Mod.esm"), Path.Combine(game.Dir, "records.txt"));
        File.SetLastWriteTimeUtc(mod, DateTime.UtcNow.AddDays(1));   // a new date alone is no change
        Assert.Equal(0, Run(recipe, "--check", output).Code);

        var bytes = File.ReadAllBytes(mod);
        bytes[^1] ^= 1;
        File.WriteAllBytes(mod, bytes);
        var one = Run(recipe, "--check", output);
        Assert.Equal((1, "RESULT: REBUILD (Mod.esm has changed)"), (one.Code, ExeTests.ResultLine(one.Stdout)));
        Assert.Contains("changed: Data/Mod.esm", one.Stdout);
        Assert.Contains("unchanged: records.txt", one.Stdout);

        File.Delete(records);
        File.AppendAllText(recipe, "# more\n");
        Assert.Equal("RESULT: REBUILD (my recipe.txt has changed, Mod.esm has changed, records.txt is missing)", ExeTests.ResultLine(Run(recipe, "--check", output).Stdout));
        Assert.All(files, f => Assert.Equal(f.Value, File.ReadAllBytes(f.Key)));
    }

    [Theory]
    [InlineData("edit Sword.esm --out Again.esm --set-text M_Sword --text x --data Data", 2, "RESULT: NOT KEPT (line 2, edit to Again.esm: REFUSED (")]
    [InlineData("edit Sword.esm --out Again.esm --compact heavy", 2, "RESULT: NOT KEPT (line 2, edit to Again.esm: CANNOT EDIT (bad arguments; see the message above); nothing was kept)")]
    [InlineData("edit Sword.esm --out Again.esm --set-light --data Data", 1, "RESULT: NOT KEPT (line 2, edit to Again.esm: NOT KEPT (the ")]
    [InlineData("edit Sword.esm --out Again.esm --type MISC --where \"Value = 3\" --set Value=4 --preview --data Data", 2, "RESULT: NOT KEPT (line 2, edit to Again.esm: it wrote no file; nothing was kept)")]
    public void A_line_that_fails_is_named_and_nothing_is_kept(string line, int exit, string result)
    {
        var (game, recipe, output) = Made("copy Data/Mod.esm --record M_Sword --data Data --out Sword.esm", line, "copy Data/Mod.esm --record M_Sword --data Data --out Third.esm");
        using var _ = game;
        var written = 0;
        if (exit == 1) EditProof.CorruptForTest = b => { if (++written == 2) b[^1] ^= 1; return b; };
        try
        {
            var (code, stdout, stderr) = Run(recipe, "--out", output);
            Assert.True(code == exit, stdout + stderr);
            Assert.StartsWith(result, ExeTests.ResultLine(stdout));
            Assert.Contains("  RESULT: KEPT (1 record copied", stdout);
            Assert.DoesNotContain("line 3:", stdout);
            Assert.False(Directory.Exists(output));
        }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>A bad line is found before any line runs, so not even the folder is made.</summary>
    [Theory]
    [InlineData("check Data/Mod.esm", "\"check\" isn't edit or copy")]
    [InlineData("sf-mod-check edit Data/Mod.esm --out New.esm --set-light", "\"sf-mod-check\" isn't edit or copy")]
    [InlineData("edit Data/Mod.esm --set-light", "--out is missing")]
    [InlineData("edit Data/Mod.esm --set-light --out ../New.esm", "--out ../New.esm isn't a plain plugin file name")]
    [InlineData("edit Data/Mod.esm --set-light --out ..\\New.esm", "--out ..\\New.esm isn't a plain plugin file name")]
    [InlineData("edit Data/Mod.esm --set-light --out C:New.esm", "--out C:New.esm isn't a plain plugin file name")]
    [InlineData("edit Data/Mod.esm --set-light --out recipe-sources.json", "--out recipe-sources.json isn't a plain plugin file name")]
    [InlineData("edit Data/Mod.esm --set-light --out New.esm --out Other.esm", "--out is given twice")]
    [InlineData("edit Data/Mod.esm --set-light --out FIRST.esm", "an earlier line makes FIRST.esm already")]
    [InlineData("edit Later.esm --set-light --out New.esm", "there is no file ")]
    [InlineData("copy Data/Mod.esm --records-from none.txt --out New.esm", "there is no file ")]
    [InlineData("edit Data/Mod.esm --out New.esm --set-light --json", "--json isn't taken on a line")]
    [InlineData("edit Data/Mod.esm --out New.esm --set-light --verbose", "--verbose isn't taken on a line")]
    [InlineData("edit Data/Mod.esm --out New.esm --set-light --log log.txt", "--log isn't taken on a line")]
    [InlineData("edit Data/Mod.esm --out New.esm --help", "--help isn't taken on a line")]
    [InlineData("edit Data/Mod.esm --out New.esm --no-such-option", "unknown option --no-such-option")]
    [InlineData("edit \"Data/Mod.esm --out New.esm --set-light", "a quote mark isn't closed")]
    public void A_bad_line_stops_the_recipe_before_it_starts(string line, string reason)
    {
        var (game, recipe, output) = Made("copy Data/Mod.esm --record M_Sword --data Data --out First.esm", line, "copy Data/Mod.esm --record M_Sword --data Data --out Later.esm");
        using var _ = game;
        var (code, stdout, _) = Run(recipe, "--out", output);
        Assert.Equal(2, code);
        Assert.StartsWith("RESULT: REFUSED (line 2: " + reason, stdout);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Nothing_that_exists_is_written_over()
    {
        var (game, recipe, output) = Made(Two);
        using var _ = game;
        Directory.CreateDirectory(output);
        Assert.Contains("RESULT: REFUSED (--out " + output + " exists already", Run(recipe, "--out", output).Stdout);
        Assert.Contains("has no recipe-sources.json, so it isn't a folder that a recipe made", Run(recipe, "--check", output).Stdout);
        Assert.Empty(Directory.GetFileSystemEntries(output));
        Directory.Delete(output);
        foreach (var file in new[] { recipe, Path.Combine(game.Dir, "records.txt") })
        {
            var before = File.ReadAllBytes(file);
            var (code, stdout, _) = Run(recipe, "--out", output, "--log", file);
            Assert.Equal((2, before.Length), (code, File.ReadAllBytes(file).Length));
            Assert.StartsWith("RESULT: CANNOT RUN (--log is the same file as ", stdout);
            Assert.False(Directory.Exists(output));
        }
    }

    [Theory]
    [InlineData("recipe refused: my recipe.txt has no command", "# only a comment", "")]
    [InlineData("recipe refused: my recipe.txt isn't UTF-8 text", "edit Data/Mod.esm --out New.esm --set-text M --text \"caf\u00e9\"")]
    public void A_file_that_holds_no_recipe_is_refused(string message, params string[] lines)
    {
        var (game, recipe, output) = Made();
        using var _ = game;
        File.WriteAllLines(recipe, lines, System.Text.Encoding.Latin1);
        var (code, _, stderr) = Run(recipe, "--out", output);
        Assert.Equal(2, code);
        Assert.StartsWith(message, stderr);
    }

    [Theory]
    [InlineData("give the recipe file")]
    [InlineData("give --out with a new folder to run the recipe, or --check", "r.txt")]
    [InlineData("give --out with a new folder to run the recipe, or --check", "r.txt", "--out", "a", "--check", "b")]
    [InlineData("give the recipe file once: got a.txt and b.txt", "a.txt", "b.txt", "--out", "c")]
    public void Wrong_arguments_are_refused(string message, params string[] args)
    {
        var (code, stdout, stderr) = Run(args);
        Assert.Equal((2, "RESULT: CANNOT RUN (bad arguments; see the message above)"), (code, stdout.TrimEnd()));
        Assert.StartsWith(message, stderr);
    }

    /// <summary>Every option of edit and copy reaches the command with its values, by the command table alone. An option they get
    /// later is tested here too.</summary>
    [Fact]
    public void Every_option_reaches_its_command()
    {
        var (game, recipe, output) = Made();
        using var _ = game;
        foreach (var spec in new[] { EditCommand.Spec, CopyCommand.Spec })
            foreach (var o in spec.Options.Where(o => !o.Output && o.Name is not ("--json" or "--verbose")))
            {
                bool Is(params Accepts[] kinds) => o.Accepts.Any(kinds.Contains);
                string[] values = o.IsSwitch ? [] : o.Parts.Length > 0 ? [.. o.Parts.Select((_, i) => $"part {i}")] : Is(Accepts.Plugin, Accepts.File) ? ["records.txt"] : ["a \"value\" 50% & more"];
                File.WriteAllText(recipe, $"{spec.Name} Data/Mod.esm --out New.esm {o.Name} {string.Join(" ", values.Select(v => $"\"{v.Replace("\"", "\\\"")}\""))}");
                var read = Recipe.Read(recipe, output);
                var want = Is(Accepts.Plugin, Accepts.File, Accepts.Folder, Accepts.DataFolder) ? values.Select(v => Path.Combine(game.Dir, v)) : values;
                Assert.Equal(["--quiet", Path.Combine(game.Data, "Mod.esm"), "--out", Path.Combine(output, "New.esm"), o.Name, .. want], Assert.Single(read.Lines).Args);
                Assert.Equal(Is(Accepts.Plugin, Accepts.File) ? 2 : 1, read.Inputs.Count);
            }
    }

    [Theory]
    [InlineData("a  b\tc", "a", "b", "c")]
    [InlineData("--text \"two words\" x", "--text", "two words", "x")]
    [InlineData("--text \"\"", "--text", "")]
    [InlineData("--text \"say \\\"go\\\" now\"", "--text", "say \"go\" now")]
    [InlineData("--text \"say \"\"go\"\" now\"", "--text", "say \"go\" now")]
    [InlineData(@"C:\Mods\My.esm ""C:\My Mods\My.esm"" \\pc\share", @"C:\Mods\My.esm", @"C:\My Mods\My.esm", @"\\pc\share")]
    [InlineData(@"--data ""C:\My Data\\"" x", "--data", @"C:\My Data\", "x")]
    [InlineData("Old=\"New one\" # no comment", "Old=New one", "#", "no", "comment")]
    public void A_line_is_split_as_a_command_line_is(string line, params string[] words) => Assert.Equal(words, Recipe.Words(line));
}
