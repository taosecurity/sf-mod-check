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

    internal static (int Code, string Stdout, string Stderr) Run(params string[] args)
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

    /// <summary>A plugin changed step by step under its own name: the lines after start name it without its folder, each reads what the
    /// one before made, and what is left is one file. The plugin's own folder still gives its master.</summary>
    [Fact]
    public void A_started_plugin_keeps_its_name_through_every_line()
    {
        var (game, recipe, output) = Made("start mods/Mod.esm", "edit Mod.esm --out Mod.esm --rename-editorids M_=New_", "clean Mod.esm --out cleaned", "edit Mod.esm --out Mod.esm --type MISC --set Value=9",
            "check Mod.esm --data empty", "clean mods/Mod.esm --out other");
        using var _ = game;
        var mods = game.Sub("mods");
        game.Sub("empty");
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Mod.MiscItems.AddNew("M_Sword").Name = "S"; b.Top<MiscItem>("B_Misc"); });
        foreach (var f in new[] { "Mod.esm", "Base.esm" }) File.Move(Path.Combine(game.Data, f), Path.Combine(mods, f));
        // the last line names the original itself, and what the lines before it made has its name
        Assert.StartsWith("RESULT: REFUSED (line 6: an earlier line makes Mod.esm already", Run(recipe, "--out", output).Stdout);
        File.WriteAllLines(recipe, File.ReadAllLines(recipe).SkipLast(1));

        var (code, stdout, stderr) = Run(recipe, "--out", output);
        Assert.True(code == 0, stdout + stderr);
        Assert.StartsWith("RESULT: KEPT (1 new file in build, made from 1 input file; check of Mod.esm: 0 errors, 0 warnings; ", ExeTests.ResultLine(stdout));
        Assert.Equal(["cleaned", "Mod.esm", "recipe-sources.json"], Directory.GetFileSystemEntries(output).Select(f => Path.GetFileName(f)!).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal("New_Sword", PatchLinksTests.Edid(Assert.Single(RawPlugin.Read(Path.Combine(output, "Mod.esm")).Records())));
        Assert.True(File.Exists(Path.Combine(output, "cleaned", "Mod.esm.clean.json")));
        Assert.Equal("RESULT: UP TO DATE (the recipe and its 1 input file are unchanged)", ExeTests.ResultLine(Run(recipe, "--check", output).Stdout).Replace("input file is", "input file are"));
    }

    /// <summary>The game's folder isn't Steam's usual one: the lines after start find it beside the plugin they change.</summary>
    [Fact]
    public void A_started_plugin_in_the_games_folder_names_that_folder()
    {
        var (game, recipe, output) = Made("start Data/Mod.esm", "edit Mod.esm --out Mod.esm --set-light", "clean Mod.esm --out cleaned", "check Mod.esm", "check Mod.esm --data .");
        using var _ = game;
        game.Mod("Starfield.esm", PluginStyle.Full, b => b.Fill(1));
        Assert.Equal([game.Data, game.Data, game.Data, game.Dir], Recipe.Read(recipe, output).Lines.Select(l => l.Args[Assert.Single(Enumerable.Range(0, l.Args.Length), i => l.Args[i] == "--data") + 1].TrimEnd('\\')));
        File.WriteAllLines(recipe, File.ReadAllLines(recipe).SkipLast(1));
        var (code, stdout, stderr) = Run(recipe, "--out", output);
        Assert.True(code == 0, stdout + stderr);
        // there was nothing to clean, so the light plugin went on as it was
        Assert.Contains("  RESULT: ALREADY CLEAN", stdout);
        Assert.Equal(Style.Light, RawHeader.Read(Path.Combine(output, "Mod.esm"))!.Style);
    }

    /// <summary>A check line prints its findings and counts as the check command does (0.42.0): a period at the end, and "1 error".</summary>
    [Fact]
    public void A_check_line_prints_its_findings_as_check_does()
    {
        var (game, recipe, output) = Made("start Data/Mod.esm", "edit Mod.esm --out Mod.esm --set-light", "check Mod.esm --data Data --editorid-prefix New_");
        using var _ = game;
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.MiscItems.AddNew("M_Sword").Name = "S");
        var (_, stdout, stderr) = Run(recipe, "--out", output);
        Assert.Matches(@"(?m)^ *ERROR \[editorid-prefix\] M_Sword .*[^.]\.\r?$", stdout + stderr);
        Assert.Matches(@"(?m)^ *RESULT: FAILED, 1 error, 0 warnings\r?$", stdout);
        Assert.Contains("check of Mod.esm: 1 error, 0 warnings; ", ExeTests.ResultLine(stdout));
    }

    [Fact]
    public void An_original_that_is_clean_already_goes_into_the_folder_as_it_is()
    {
        var (game, recipe, output) = Made("clean Data/Mod.esm --out cleaned --data Data");
        using var _ = game;
        var (code, stdout, stderr) = Run(recipe, "--out", output);
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(File.ReadAllBytes(Path.Combine(game.Data, "Mod.esm")), File.ReadAllBytes(Path.Combine(output, "Mod.esm")));
    }

    /// <summary>What a line that fails late leaves: nothing, also not the folders of clean and of a file made again.</summary>
    [Fact]
    public void Folders_of_a_recipe_that_fails_are_deleted()
    {
        var (game, recipe, output) = Made("start Data/Mod.esm", "clean Mod.esm --out cleaned --data Data", "edit Mod.esm --out Mod.esm --set-text None --text x --data Data");
        using var _ = game;
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(1); b.Top<MiscItem>("B_Misc"); });
        var (code, stdout, stderr) = Run(recipe, "--out", output);
        Assert.StartsWith("RESULT: NOT KEPT (line 3, edit to Mod.esm: REFUSED (", ExeTests.ResultLine(stdout));
        Assert.Equal(2, code);
        Assert.False(Directory.Exists(output), stderr);
    }

    static string Stamp(string stdout) => System.Text.RegularExpressions.Regex.Match(ExeTests.ResultLine(stdout), "stamp ([0-9a-f]{12})\\)$").Groups[1].Value;

    /// <summary>Lines are listed with their numbers in the file, added at its end and taken out, and the rest stays byte for byte.</summary>
    [Theory]
    [InlineData("\n", false)]
    [InlineData("\r\n", true)]
    public void Lines_are_listed_added_and_removed(string end, bool mark)
    {
        var (game, recipe, output) = Made();
        using var _ = game;
        var top = string.Join(end, "# mine  ", "", "  copy Data/Mod.esm --record M_Sword --data Data --out Sword.esm", "\t# caf\u00e9", "edit None.esm --out Bad.esm --set-light");
        File.WriteAllText(recipe, top, new System.Text.UTF8Encoding(mark));
        var before = File.ReadAllBytes(recipe);

        var list = Run(recipe, "--list");
        Assert.Equal(0, list.Code);
        Assert.Contains("line 3: copy Data/Mod.esm --record M_Sword --data Data --out Sword.esm\n", list.Stdout.Replace("\r", ""));
        Assert.Matches(@"line 5: edit None\.esm --out Bad\.esm --set-light\r?\n  can't run yet: there is no file .*None\.esm, and no earlier line makes a None\.esm\.", list.Stdout);
        Assert.StartsWith("RESULT: LISTED (2 lines, 1 can't run yet; stamp ", ExeTests.ResultLine(list.Stdout));

        // the reader of a run says no, so nothing is saved
        var bad = Run(recipe, "--add", "edit Sword.esm --out Sword-light.esm --no-such-option");
        Assert.Equal(2, bad.Code);
        Assert.StartsWith("RESULT: REFUSED (line 6: unknown option --no-such-option", bad.Stdout);
        Assert.Equal(2, Run(recipe, "--add", "# a comment").Code);
        Assert.Equal(before, File.ReadAllBytes(recipe));

        const string more = "edit Sword.esm --out Sword-light.esm --set-light --data Data";
        var added = Run(recipe, "--add", more);
        Assert.True(added.Code == 0, added.Stderr);
        Assert.StartsWith("RESULT: ADDED (line 6 of my recipe.txt; stamp ", ExeTests.ResultLine(added.Stdout));
        Assert.Equal([.. before, .. System.Text.Encoding.UTF8.GetBytes(end + more + end)], File.ReadAllBytes(recipe));

        // the old list's stamp is no use now, and line 6 reads what line 3 makes
        var old = Run(recipe, "--remove", "5", "--stamp", Stamp(list.Stdout));
        Assert.Equal(2, old.Code);
        Assert.Contains("isn't the file that was listed: its stamp is " + Stamp(added.Stdout), old.Stderr);
        Assert.Contains("line 6 needs line 3: without it, there is no file ", Run(recipe, "--remove", "3", "--stamp", Stamp(added.Stdout)).Stderr);
        Assert.Contains("has no command on line 4", Run(recipe, "--remove", "4", "--stamp", Stamp(added.Stdout)).Stderr);

        var gone = Run(recipe, "--remove", "5", "--stamp", Stamp(added.Stdout));
        Assert.True(gone.Code == 0, gone.Stderr);
        Assert.StartsWith("RESULT: REMOVED (line 5 of my recipe.txt; stamp ", ExeTests.ResultLine(gone.Stdout));
        Assert.Equal((mark ? "\ufeff" : "") + top.Replace("edit None.esm --out Bad.esm --set-light", more + end), System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(recipe)));
        Assert.Equal(Stamp(gone.Stdout), Stamp(Run(recipe, "--list").Stdout));
        Assert.Equal(0, Run(recipe, "--out", output).Code);
    }

    /// <summary>A line's arguments are read by its command too: a line that this refuses isn't saved, is listed, and stops a run before its first line.</summary>
    [Theory]
    [InlineData("check Data/Mod.esm --max x", "--max needs a whole number of lines")]
    [InlineData("check --no-assets", "check needs a plugin")]
    [InlineData("edit Data/Mod.esm --out New.esm --rename-editorids New_", "--rename-editorids ")]
    [InlineData("edit Data/Mod.esm --out New.esm --compact heavy", "--compact takes light or medium, not \"heavy\"")]
    [InlineData("edit Data/Mod.esm --out New.esm --data Data", "the line names no change for edit to make")]
    [InlineData("edit Data/Mod.esm --out New.esm --set-text M_Sword", "--set-text ")]
    [InlineData("clean Data/Mod.esm --out cleaned --profile P", "--profile belongs to --mo2")]
    [InlineData("copy Data/Mod.esm --out New.esm", "name at least one record")]
    [InlineData("copy Data/Mod.esm --record M_Sword --as-new --out New.esm", "--as-new needs --prefix")]
    public void A_line_that_its_command_refuses_is_a_mistake(string line, string reason)
    {
        var (game, recipe, output) = Made("copy Data/Mod.esm --record M_Sword --data Data --out First.esm");
        using var _ = game;
        var before = File.ReadAllBytes(recipe);
        var add = Run(recipe, "--add", line);
        Assert.Equal(2, add.Code);
        Assert.StartsWith("RESULT: REFUSED (line 2: " + reason, add.Stdout);
        Assert.Equal(before, File.ReadAllBytes(recipe));
        File.AppendAllText(recipe, line + "\n");
        var list = Run(recipe, "--list").Stdout;
        Assert.Contains("  can't run yet: " + reason, list);
        Assert.StartsWith("RESULT: LISTED (2 lines, 1 can't run yet; ", ExeTests.ResultLine(list));
        Assert.StartsWith("RESULT: REFUSED (line 2: " + reason, Run(recipe, "--out", output).Stdout);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>What the help says of --add, --list and --out: each kind of line that isn't saved.</summary>
    [Fact]
    public void The_help_says_which_lines_add_refuses()
    {
        const string add = "A line isn't saved when it has an option that its command doesn't take, lacks one that it needs, or reads a file that isn't there. " +
            "A run can still stop at a saved line, for example for a wrong value, or for a folder, master, field or record that doesn't exist.";
        const string list = "the recipe's lines with their numbers, why --add wouldn't save a line, and the file's stamp";
        var help = System.Text.RegularExpressions.Regex.Replace(RecipeCommand.Usage, @"\s+", " ");
        Assert.All([add, list, "With a clean line, it can't be inside the game's Data folder"], s => Assert.Contains(s, help));
        Assert.Contains(add, RecipeCommand.Spec.Option("--add")!.Help);
        Assert.Contains(list, RecipeCommand.Spec.Option("--list")!.Help);
        Assert.Contains("with a clean line in the recipe it can't be inside the game's Data folder", RecipeCommand.Spec.Option("--out")!.Help);

        var (game, recipe, _) = Made();
        using var _ = game;
        foreach (var (line, reason) in new[] { ("edit Data/Mod.esm --out New.esm --most 3", "unknown option --most"), ("copy Data/Mod.esm --record M_Sword --as-new --out New.esm", "--as-new needs --prefix"),
            ("edit Data/Mod.esm --out New.esm --import-text none.tsv", "there is no file ") })
        {
            File.WriteAllText(recipe, "");
            Assert.StartsWith("RESULT: REFUSED (line 1: " + reason, Run(recipe, "--add", line).Stdout);
            Assert.Equal("", File.ReadAllText(recipe));
            File.WriteAllText(recipe, line);
            Assert.Contains("  can't run yet: " + reason, Run(recipe, "--list").Stdout);
        }
    }

    /// <summary>The help's other half: these lines are saved and listed with nothing against them, and a run stops at them.</summary>
    [Theory]
    [InlineData("edit Data/Mod.esm --out New.esm --set-light --data NoSuch")]
    [InlineData("edit Data/Mod.esm --out New.esm --set-light --data Data --masters-dir NoSuch")]
    [InlineData("edit Data/Mod.esm --out New.esm --add-master None.esm --data Data")]
    [InlineData("edit Data/Mod.esm --out New.esm --type ACTIV --set Value=9 --data Data")]
    [InlineData("edit Data/Mod.esm --out New.esm --type MISC --where FormKey --set Value=9 --data Data")]
    [InlineData("edit Data/Mod.esm --out New.esm --type MISC --set Valeu=9 --data Data")]
    [InlineData("edit Data/Mod.esm --out New.esm --type MISC --set Value=9 --preview --data Data")]
    [InlineData("copy Data/Mod.esm --out New.esm --record M_None --data Data")]
    public void A_run_can_still_stop_at_a_saved_line(string line)
    {
        var (game, recipe, output) = Made();
        using var _ = game;
        Assert.StartsWith("RESULT: ADDED (line 1 ", ExeTests.ResultLine(Run(recipe, "--add", line).Stdout));
        Assert.StartsWith("RESULT: LISTED (1 line; stamp ", ExeTests.ResultLine(Run(recipe, "--list").Stdout));
        var (code, stdout, _) = Run(recipe, "--out", output);
        Assert.Equal(2, code);
        Assert.StartsWith("RESULT: NOT KEPT (line 1, ", ExeTests.ResultLine(stdout));
        Assert.False(Directory.Exists(output));
    }

    /// <summary>For a window: the list as JSON, and a recipe made from nothing.</summary>
    [Fact]
    public void A_new_recipe_starts_with_its_first_line_and_lists_as_json()
    {
        var (game, recipe, _) = Made();
        using var _ = game;
        File.Delete(recipe);
        Assert.Equal(2, Run(recipe, "--list").Code);
        Assert.Equal(2, Run(recipe, "--add", "edit None.esm --out New.esm --set-light").Code);
        Assert.False(File.Exists(recipe));
        // a line that ends in a plugin's name doesn't make the file a load order
        File.Copy(Path.Combine(game.Data, "Mod.esm"), Path.Combine(game.Dir, "Mod.esm"));
        Assert.Equal(0, Run(recipe, "--add", "start Mod.esm").Code);
        Assert.Equal(0, Run(recipe, "--add", "edit Mod.esm --out Mod.esm --set-light").Code);
        File.AppendAllText(recipe, "check Other.esm\n");
        var root = System.Text.Json.JsonDocument.Parse(Run(recipe, "--list", "--json").Stdout).RootElement;
        Assert.Equal(12, root.GetProperty("stamp").GetString()!.Length);
        Assert.Equal([(1, "start Mod.esm", false), (2, "edit Mod.esm --out Mod.esm --set-light", false), (3, "check Other.esm", true)],
            root.GetProperty("lines").EnumerateArray().Select(l => (l.GetProperty("number").GetInt32(), l.GetProperty("text").GetString()!, l.GetProperty("problem").GetString() != null)));

        // without line 2, line 1's plugin would still be read, so it can go; a plugin itself is no recipe
        Assert.Equal(0, Run(recipe, "--remove", "2", "--stamp", root.GetProperty("stamp").GetString()!).Code);
        var list = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllText(list, "# a load order\n*Mod.esm\n");
        Assert.Contains("Plugins.txt isn't a recipe: none of its lines is a command", Run(list, "--add", "start Data/Mod.esm").Stderr);
        Assert.Equal(2, Run(Path.Combine(game.Data, "Mod.esm"), "--add", "start Mod.esm").Code);
        Assert.Equal(2, Run(Path.Combine(game.Dir, "New.esm"), "--add", "start Mod.esm").Code);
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
    [InlineData("edit Sword.esm --out Again.esm --set-light --data Data", 1, "RESULT: NOT KEPT (line 2, edit to Again.esm: NOT KEPT (the ")]
    [InlineData("edit Sword.esm --out Sword.esm --set-light --data Data", 1, "RESULT: NOT KEPT (line 2, edit to Sword.esm: NOT KEPT (the ")]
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
    [InlineData("find Data/Mod.esm", "\"find\" isn't a command that a recipe takes")]
    [InlineData("sf-mod-check edit Data/Mod.esm --out New.esm --set-light", "\"sf-mod-check\" isn't a command that a recipe takes")]
    [InlineData("edit First.esm --set-light --out <fill in: a name>.esm", "a blank isn't filled in yet: <fill in: a name>")]
    [InlineData("edit First.esm --set-light --out Next.esm <Fill in: yes", "a blank isn't filled in yet: <Fill in: yes")]
    [InlineData("copy First.esm --record M_Sword --out First.esm", "an earlier line makes First.esm already")]
    [InlineData("clean Data/Mod.esm", "--out is missing")]
    [InlineData("clean Data/Mod.esm --out ../cleaned", "--out ../cleaned isn't a plain folder name")]
    [InlineData("clean Data/Mod.esm --out Mod.esm", "--out Mod.esm isn't a plain folder name")]
    [InlineData("clean Data/Mod.esm --out .", "--out . isn't a plain folder name")]
    [InlineData("clean records.txt --out cleaned", "clean takes one plugin in a recipe")]
    [InlineData("clean Data/Mod.esm --out cleaned --preview", "--preview isn't taken on a line")]
    [InlineData("clean Data/Mod.esm --out cleaned --json", "--json isn't taken on a line")]
    [InlineData("check First.esm --fix-plan more.txt", "--fix-plan isn't taken on a line")]
    [InlineData("start", "start takes one plugin")]
    [InlineData("start records.txt", "records.txt isn't a plugin")]
    [InlineData("start Data/None.esm", "there is no file ")]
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
    [InlineData("recipe refused: my recipe.txt has no command that makes a file", "start Data/Mod.esm", "check Mod.esm --data Data")]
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
    [InlineData("give --out with a new folder to run the recipe, or --check", "r.txt", "--list", "--add", "x")]
    [InlineData("--remove needs --stamp", "r.txt", "--remove", "3")]
    [InlineData("--stamp goes with --remove", "r.txt", "--list", "--stamp", "3")]
    [InlineData("--json goes with --list", "r.txt", "--out", "a", "--json")]
    [InlineData("--remove needs a line number from --list, not \"0\"", "r.txt", "--remove", "0", "--stamp", "a")]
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
        foreach (var spec in new[] { EditCommand.Spec, CopyCommand.Spec, CleanCommand.Spec, CheckCli.Spec })
            foreach (var o in spec.Options.Where(o => !o.NotBuilt && !o.Output && o.Name is not ("--json" or "--verbose" or "--all" or "--no-hints" or "--plugins-from") && !(o.Name == "--preview" && spec == CleanCommand.Spec)))
            {
                bool Is(params Accepts[] kinds) => o.Accepts.Any(kinds.Contains);
                var made = spec == CleanCommand.Spec ? "cleaned" : "New.esm";
                string[] values = o.IsSwitch ? [] : o.Parts.Length > 0 ? [.. o.Parts.Select((_, i) => $"part {i}")] : Is(Accepts.Plugin, Accepts.Archive, Accepts.File, Accepts.LoadOrder) ? ["records.txt"] : ["a \"value\" 50% & more"];
                File.WriteAllText(recipe, $"{spec.Name} Data/Mod.esm {(spec.WritesTo == null ? "" : $"--out {made}")} {o.Name} {string.Join(" ", values.Select(v => $"\"{v.Replace("\"", "\\\"")}\""))}");
                var read = Recipe.Of(File.ReadAllText(recipe), game.Dir, output);
                var want = Is(Accepts.Plugin, Accepts.Archive, Accepts.File, Accepts.LoadOrder, Accepts.Folder, Accepts.DataFolder, Accepts.Mo2Folder) ? values.Select(v => Path.Combine(game.Dir, v)) : values;
                Assert.Equal(["--quiet", Path.Combine(game.Data, "Mod.esm"), .. spec.WritesTo == null ? Array.Empty<string>() : ["--out", Path.Combine(output, made)], o.Name, .. want], Assert.Single(read.Lines).Args);
                Assert.Equal(Is(Accepts.Plugin, Accepts.Archive, Accepts.File, Accepts.LoadOrder) ? 2 : 1, read.Inputs.Count);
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
