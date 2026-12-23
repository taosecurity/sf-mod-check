// The replaced-files gate (ReplacedGate.cs): every game, archive and mod here is made up in the test.
using System.Text.Json;
using SfModCheck;
using Xunit;

namespace SfModCheck.Tests;

public class ReplacedGateTests
{
    static byte[] Ba2(params string[] names) => TriageFilesTests.Gnrl(names.Select(n => (n, 10u, false)).ToArray());

    static readonly (string, byte[])[] Game =
    [
        ("Starfield - Misc.ba2", Ba2("Scripts\\DoorScript.pex", "scripts\\fragments\\quests\\qf_made_01.pex", "misc\\list.txt")),
        ("Starfield - Textures01.ba2", Ba2("textures\\helmet\\color.dds", "textures\\boots\\color.dds")),
    ];

    /// <summary>A mod folder with these files, triage's context for it, and the gate's answer for this names text.</summary>
    static ReplacedGate.Answer Run(Sandbox s, string names, (string Rel, byte[] Bytes)[] mod, (string Name, byte[] Bytes)[]? game = null,
        bool hasGame = true, List<(string, string)>? skipped = null, Action<TriageContext>? also = null,
        TriageInputKind kind = TriageInputKind.Folder)
    {
        var data = s.Sub("Game\\Data");
        if (hasGame) File.WriteAllText(Path.Combine(data, "Starfield.esm"), "x");
        foreach (var (n, b) in game ?? Game) File.WriteAllBytes(Path.Combine(data, n), b);
        var root = s.Sub("Mod");
        foreach (var (rel, bytes) in mod)
        {
            var p = Path.Combine(root, rel.Replace('\\', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, bytes);
        }
        var (_, files) = TriageCommand.Gather(TriageInputKind.Folder, root, "unused");
        var c = new TriageContext
        {
            Options = new TriageOptions { DataDir = data }, Kind = kind, InputPath = root, Root = root, Files = files,
            DataPrefix = "", DataDir = data, Work = s.Sub("work"), Report = new TriageReport { InputName = "Mod.zip", HasGame = hasGame, DataDir = data },
            Skipped = skipped ?? [],
        };
        VanillaIndex.ForgetLoaded();
        also?.Invoke(c);
        var text = Path.Combine(s.Dir, "names.txt");
        File.WriteAllText(text, names);
        return ReplacedGate.Check(new(c, text));
    }

    static string[] Paths(ReplacedGate.Answer a) => a.Items.Select(i => i.Path).ToArray();

    [Fact]
    public void Loose_and_archive_files_fail_until_the_text_names_them()
    {
        (string, byte[])[] mod = [("Scripts\\DoorScript.pex", [1]), ("MyMod - Main.ba2", Ba2("misc\\list.txt", "scripts\\mine.pex"))];
        using var s = new Sandbox();
        var a = Run(s, "It changes a door.", mod);
        Assert.Equal(ReplacedGate.Outcome.NotNamed, a.Outcome);
        Assert.Equal(["misc\\list.txt", "scripts\\doorscript.pex"], Paths(a));
        Assert.Equal(2, a.NotNamed);
        Assert.Equal(("Starfield - Misc.ba2", "doorscript", "mymod - main.ba2"), (a.Items[0].GameArchive, a.Items[1].Script, a.Items[0].ModFiles.Single()));
        Assert.Equal("2 replaced game files aren't named in names.txt", ReplacedGate.Verdict(a));

        using var s2 = new Sandbox();
        var b = Run(s2, "Intro.\r\nIt replaces the game's DoorScript,\r\nand misc/list.txt.", mod);
        Assert.Equal(ReplacedGate.Outcome.Pass, b.Outcome);
        Assert.Equal([(3, "and misc/list.txt."), (2, "It replaces the game's DoorScript,")], b.Items.Select(i => (i.Line, i.LineText!)));
        Assert.Equal("2 replaced game files, and each is named in names.txt", ReplacedGate.Verdict(b));
    }

    [Fact]
    public void A_mod_that_replaces_nothing_passes()
    {
        using var s = new Sandbox();
        var a = Run(s, "", [("MyMod - Main.ba2", Ba2("scripts\\mine.pex")), ("Textures\\mine\\color.dds", [1])]);
        Assert.Equal(ReplacedGate.Outcome.Pass, a.Outcome);
        Assert.Empty(a.Items);
        Assert.Equal("the mod replaces no game file", ReplacedGate.Verdict(a));
    }

    [Fact]
    public void An_unreadable_game_archive_fails_on_its_own()
    {
        using var s = new Sandbox();
        var a = Run(s, "", [("readme.txt", [1])], [.. Game, ("Starfield - Meshes01.ba2", [1, 2, 3])]);
        Assert.Equal(ReplacedGate.Outcome.NotChecked, a.Outcome);
        Assert.Equal("Starfield - Meshes01.ba2", a.NotChecked.Single().What);
        Assert.Equal("can't tell which game files the mod replaces; 1 thing couldn't be checked", ReplacedGate.Verdict(a));

        // with an unnamed file too, both are told
        using var s2 = new Sandbox();
        var b = Run(s2, "", [("Scripts\\DoorScript.pex", [1])], [.. Game, ("Starfield - Meshes01.ba2", [1, 2, 3])]);
        Assert.Equal(ReplacedGate.Outcome.NotNamed, b.Outcome);
        Assert.Equal("1 replaced game file isn't named in names.txt; 1 thing couldn't be checked", ReplacedGate.Verdict(b));
    }

    [Fact]
    public void No_game_no_game_archives_an_unreadable_mod_archive_or_a_skipped_link_is_not_checked()
    {
        using var s = new Sandbox();
        Assert.Equal("the game", Run(s, "", [("a.txt", [1])], hasGame: false).NotChecked.Single().What);
        using var s2 = new Sandbox();
        Assert.Contains("no official archives", Run(s2, "", [("a.txt", [1])], []).NotChecked.Single().Why);
        using var s3 = new Sandbox();
        var a = Run(s3, "", [("MyMod - Main.ba2", [9, 9])], skipped: [("linked", TriageCommand.LinkWhy)]);
        Assert.Equal(ReplacedGate.Outcome.NotChecked, a.Outcome);
        Assert.Equal(["linked", "mymod - main.ba2"], a.NotChecked.Select(u => u.What));
    }

    [Fact]
    public void An_xbox_archive_counts_and_shares_one_row_with_its_pc_twin()
    {
        using var s = new Sandbox();
        var a = Run(s, "", [("MyMod - Main.ba2", Ba2("scripts\\doorscript.pex")), ("MyMod - Main_xbox.ba2", Ba2("scripts\\doorscript.pex", "misc\\list.txt"))]);
        Assert.Equal(["misc\\list.txt", "scripts\\doorscript.pex"], Paths(a));
        Assert.Equal(["mymod - main_xbox.ba2"], a.Items[0].ModFiles);
        Assert.Equal(["mymod - main.ba2", "mymod - main_xbox.ba2"], a.Items[1].ModFiles);
    }

    [Fact]
    public void A_game_archive_nothing_loads_by_default_still_counts()
    {
        // no SFBGS050.esm in Data and no INI list names either archive
        using var s = new Sandbox();
        var a = Run(s, "", [("meshes\\dlc.nif", [1]), ("meshes\\old.nif", [1])],
            [.. Game, ("SFBGS050 - Main.ba2", Ba2("meshes\\dlc.nif")), ("Starfield - Unlisted.ba2", Ba2("meshes\\old.nif"))]);
        Assert.Equal(["SFBGS050 - Main.ba2", "Starfield - Unlisted.ba2"], a.Items.Select(i => i.GameArchive));
    }

    [Fact]
    public void A_file_deep_in_an_installers_folders_counts()
    {
        using var s = new Sandbox();
        var a = Run(s, "", [("Options\\Red\\Extra\\Textures\\Helmet\\Color.dds", [1]), ("Textures\\mod\\misc\\list.txt", [1]), ("Options\\Interface\\Textures\\Boots\\Color.dds", [1]), ("Options\\Interface\\Data\\Scripts\\DoorScript.pex", [1])]);
        Assert.Equal(["scripts\\doorscript.pex", "textures\\boots\\color.dds", "textures\\helmet\\color.dds"], Paths(a));   // the second one lands in textures\mod, not in misc
    }

    [Fact]
    public void The_games_own_plugin_or_archive_shipped_whole_counts_and_other_files_named_like_one_are_read()
    {
        using var s = new Sandbox();
        var a = Run(s, "ships ShatteredSpace.esm", [("ShatteredSpace.esm", [1]), ("Starfield - Misc.ba2", Ba2("misc\\list.txt")), ("Starfield - MyMod.ba2", Ba2("scripts\\doorscript.pex"))]);
        Assert.Equal(["scripts\\doorscript.pex", "shatteredspace.esm", "starfield - misc.ba2"], Paths(a));
        Assert.Equal([false, true, false], a.Items.Select(i => i.Named));
    }

    [Fact]
    public void An_archive_inside_the_mod_and_a_plugin_given_alone_are_not_checked()
    {
        using var s = new Sandbox();
        var a = Run(s, "", [("Optional\\Door fix.zip", [1])]);
        Assert.Equal((ReplacedGate.Outcome.NotChecked, "optional\\door fix.zip"), (a.Outcome, a.NotChecked.Single().What));
        using var s2 = new Sandbox();
        var b = Run(s2, "", [("MyMod.esm", [1])], kind: TriageInputKind.Plugin);
        Assert.Equal((ReplacedGate.Outcome.NotChecked, "loose files"), (b.Outcome, b.NotChecked.Single().What));
    }

    [Fact]
    public void A_video_the_game_ships_loose_counts()
    {
        using var s = new Sandbox();
        File.WriteAllText(Path.Combine(s.Sub("Game\\Data\\Video"), "Mine.bk2"), "x");   // the mod is installed on this PC
        var a = Run(s, "", [("Video\\MainMenuLoop.bk2", [1]), ("Video\\Mine.bk2", [1])]);
        Assert.Equal(["video\\mainmenuloop.bk2"], Paths(a));
        Assert.Contains("mainmenuloop.bk2 (the game's own file in Data), replaced by video\\mainmenuloop.bk2", ReplacedGate.Text(a));
        Assert.Contains("Compared with 2 game archives on this PC.", ReplacedGate.Text(a));
    }

    [Fact]
    public void A_material_in_the_games_database_counts_and_an_unreadable_database_is_not_checked()
    {
        // one entry of a material database: the file name's CRC, "mat\0", the folder's CRC
        var id = AssetFiles.MaterialId("materials\\helmet\\shell.mat");
        byte[] cdb = [.. BitConverter.GetBytes((uint)id), .. "mat\0"u8, .. BitConverter.GetBytes((uint)(id >> 32))];
        (string, byte[])[] mod = [("Materials\\Helmet\\Shell.mat", [1]), ("MyMod - Main.ba2", Ba2("materials\\helmet\\mine.mat"))];
        using var s = new Sandbox();
        var a = Run(s, "", mod, [.. Game, ("Starfield - Materials.ba2", AssetFilesTests.Gnrl(("materials\\materialsbeta.cdb", cdb)))]);
        Assert.Equal(["materials\\helmet\\shell.mat"], Paths(a));
        Assert.Equal("Starfield - Materials.ba2 (materials\\materialsbeta.cdb)", a.Items[0].GameArchive);
        Assert.Empty(a.NotChecked);

        using var s2 = new Sandbox();
        var b = Run(s2, "", mod, [.. Game, ("Starfield - Materials.ba2", Ba2("materials\\materialsbeta.cdb"))]);   // its records point past the end
        Assert.Equal(ReplacedGate.Outcome.NotChecked, b.Outcome);
        Assert.Contains("material database", b.NotChecked.Single().Why);

        using var s3 = new Sandbox();   // the game's own database is nowhere
        Assert.Equal("materials\\materialsbeta.cdb", Run(s3, "", mod).NotChecked.Single().What);
    }

    [Fact]
    public void The_rows_match_triages_own_table()
    {
        using var s = new Sandbox();
        TriageContext? c = null;
        var a = Run(s, "", [("Data\\Scripts\\DoorScript.pex", [1]), ("MyMod - Main.ba2", Ba2("misc\\list.txt", "textures\\boots\\color.dds"))],
            also: x => { c = x; _ = TriageFiles.Run(x).ToList(); });
        var rows = c!.Report.Tables.Single(t => t.Title == "Game files this mod replaces").Rows;
        Assert.Equal(3, rows.Count);
        Assert.Equal(rows.Select(r => $"{r[1]}|{r[2]}|{r[0]}").Order(StringComparer.Ordinal), a.Items.Select(i => $"{i.Path}|{i.GameArchive}|{i.ModFiles.Single()}"));
    }

    [Theory]
    // a script: its own name or its full name, whole and in any case
    [InlineData("replaces QF_Made_01.pex", "scripts\\fragments\\quests\\qf_made_01.pex", true)]
    [InlineData("replaces Fragments:Quests:QF_Made_01", "scripts\\fragments\\quests\\qf_made_01.pex", true)]
    [InlineData("replaces Other:QF_Made_01", "scripts\\fragments\\quests\\qf_made_01.pex", false)]
    [InlineData("MyDoorScript and DoorScripts and DoorScript_2", "scripts\\doorscript.pex", false)]
    [InlineData("LockScript/DoorScript", "scripts\\doorscript.pex", true)]
    [InlineData("Scripts/Source/DoorScript.psc", "scripts\\doorscript.pex", true)]
    [InlineData("Options\\Red\\misc\\list.txt", "misc\\list.txt", true)]
    [InlineData("Data\\Scripts\\DoorScript.pex", "scripts\\doorscript.pex", true)]
    [InlineData("Fragments/Quests/QF_Made_01", "scripts\\fragments\\quests\\qf_made_01.pex", true)]
    [InlineData("textures\\misc\\list.txt", "misc\\list.txt", false)]
    [InlineData("C:\\Game\\Data\\misc\\list.txt", "misc\\list.txt", true)]
    [InlineData("./misc/list.txt", "misc\\list.txt", true)]
    [InlineData("MyDoorScript, then doorscript", "scripts\\doorscript.pex", true)]
    // any other file: its file name, and its own folders when some are written
    [InlineData("color.dds", "textures\\helmet\\color.dds", true)]
    [InlineData("(Color.DDS)", "textures\\helmet\\color.dds", true)]
    [InlineData("- color.dds", "textures\\helmet\\color.dds", true)]
    [InlineData("the color", "textures\\helmet\\color.dds", false)]
    [InlineData("old-color.dds my.color.dds newcolor.dds color.dds2", "textures\\helmet\\color.dds", false)]
    [InlineData("textures/helmet/color.dds", "textures\\helmet\\color.dds", true)]
    [InlineData("x Data\\Textures\\Helmet\\Color.dds", "textures\\helmet\\color.dds", true)]
    [InlineData("the helmet\\color.dds", "textures\\helmet\\color.dds", true)]
    [InlineData("helmet\\color.dds", "textures\\helmet\\color.dds", true)]
    [InlineData("textures\\boots\\color.dds", "textures\\helmet\\color.dds", false)]
    [InlineData("bighelmet\\color.dds", "textures\\helmet\\color.dds", false)]
    [InlineData("other\\helmet\\color.dds", "textures\\helmet\\color.dds", false)]
    [InlineData("boots\\color.dds and helmet\\color.dds", "textures\\helmet\\color.dds", true)]
    public void Naming_takes_whole_words(string text, string path, bool named) =>
        Assert.Equal(named, ReplacedGate.NamedAt(text, path, path.StartsWith("scripts\\") ? TriageFiles.ScriptName(path) : null) >= 0);

    [Fact]
    public void A_names_file_that_is_missing_or_not_text_is_refused()
    {
        using var s = new Sandbox();
        Assert.Null(ReplacedGate.ReadNames(Path.Combine(s.Dir, "none.txt"), out var why));
        Assert.Contains("none.txt", why);
        var doc = Path.Combine(s.Dir, "a.docx");
        File.WriteAllBytes(doc, [80, 75, 0, 0]);
        Assert.Null(ReplacedGate.ReadNames(doc, out why));
        Assert.Contains("isn't plain text", why);
        Assert.Contains("isn't plain text", Assert.Throws<InvalidDataException>(() => Run(s, "a\0b", [("a.txt", [1])])).Message);
    }

    [Fact]
    public void Text_escapes_names_and_says_when_a_list_is_cut_and_JSON_has_every_row()
    {
        using var s = new Sandbox();
        var a = Run(s, "color.dds \u202E here", [("Scripts\\DoorScript.pex", [1]), ("misc\\list.txt", [1]), ("textures\\helmet\\color.dds", [1])],
            skipped: [("odd\nname", "why")]);
        var text = ReplacedGate.Text(a, 1);
        Assert.Contains("replaces: 3 found, 1 named in", text);
        Assert.Contains("NOT CHECKED  odd\\nname: why", text);
        Assert.Contains("NOT NAMED    misc\\list.txt, in the game's Starfield - Misc.ba2, replaced by misc\\list.txt", text);
        Assert.Contains("NOT NAMED    and 1 more (the JSON report lists every one)", text);
        Assert.Contains("line 1: color.dds \\u202e here", text);

        var o = JsonShape.Exactly(JsonDocument.Parse(ReplacedGate.Json(a)).RootElement, "gate", "mod:string", "names_file:string", "game_archives:array", "outcome:string",
            "replaced_count:number", "not_named_count:number", "not_checked_count:number", "replaced:array", "not_checked:array");
        Assert.Equal(("not_named", 3, 2, 1), (o.GetProperty("outcome").GetString(), o.GetProperty("replaced_count").GetInt32(), o.GetProperty("not_named_count").GetInt32(), o.GetProperty("not_checked_count").GetInt32()));
        Assert.Equal(3, o.GetProperty("replaced").GetArrayLength());
        foreach (var r in o.GetProperty("replaced").EnumerateArray())
        {
            var named = r.GetProperty("named").GetBoolean();   // the line and its text are there only for a named file
            JsonShape.Exactly(r, "replaced", "path:string", "script:string?", "game_archive:string?", "mod_files:array", "named:bool",
                named ? "line:number" : "line:string?", named ? "line_text:string" : "line_text:string?");
        }
        JsonShape.Exactly(o.GetProperty("not_checked")[0], "not_checked", "what:string", "why:string");
    }

    [Fact]
    public void Text_shows_the_part_of_a_long_line_that_names_the_file()
    {
        using var s = new Sandbox();
        var a = Run(s, new string('a', 300) + " DoorScript " + new string('b', 300), [("Scripts\\DoorScript.pex", [1])]);
        Assert.Contains($"line 1: ...{new string('a', 49)} DoorScript {new string('b', 49)}...", ReplacedGate.Text(a));
        Assert.Equal(612, a.Items.Single().LineText!.Length);
    }

    // ---- triage --fail-on-replaced (TriageCommand.cs) ----

    /// <summary>A game folder with Game's archives, a mod folder that replaces two of its scripts, and a description.</summary>
    static (string Game, string Mod, string Names, string Out) Setup(Sandbox s, string names)
    {
        var game = s.Sub("Game");
        Directory.CreateDirectory(Path.Combine(game, "Data"));
        File.WriteAllText(Path.Combine(game, "Data", "Starfield.esm"), "x");
        foreach (var (n, b) in Game) File.WriteAllBytes(Path.Combine(game, "Data", n), b);
        var mod = s.Sub("ExampleMod");
        File.WriteAllBytes(Path.Combine(mod, "ExampleMod - Main.ba2"), Ba2("scripts\\doorscript.pex", "scripts\\fragments\\quests\\qf_made_01.pex", "scripts\\mine.pex"));
        var text = Path.Combine(s.Dir, "description.txt");
        File.WriteAllText(text, names);
        return (game, mod, text, Path.Combine(s.Dir, "report"));
    }

    [Fact]
    public void Triage_fails_until_the_text_names_each_replaced_file()
    {
        using var s = new Sandbox();
        var (game, mod, names, dir) = Setup(s, "It replaces the game's DoorScript.");
        var json = Path.Combine(dir, "ExampleMod-triage-replaced.json");
        var (code, stdout, stderr) = ExeTests.RunSplit("triage", mod, "--game", game, "--out", dir, "--fail-on-replaced", names);
        Assert.True(code == 1, stdout + stderr);
        Assert.Contains("Game files ExampleMod replaces: 2 found, 1 named in", stdout);
        Assert.Contains("NOT NAMED    scripts\\fragments\\quests\\qf_made_01.pex", stdout);
        Assert.Contains($"{Environment.NewLine}REPORT WRITTEN (", stdout);
        Assert.Equal($"RESULT: NOT NAMED (1 replaced game file isn't named in description.txt) {json}", ExeTests.ResultLine(stdout));
        Assert.Equal("not_named", JsonDocument.Parse(File.ReadAllText(json)).RootElement.GetProperty("outcome").GetString());
        Assert.True(File.Exists(Path.Combine(dir, "ExampleMod-triage.html")));

        File.AppendAllText(names, "\nAnd QF_Made_01.");
        (code, stdout, stderr) = ExeTests.RunSplit("triage", mod, "--game", game, "--out", dir, "--fail-on-replaced", names, "--quiet");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal($"RESULT: OK (2 replaced game files, and each is named in description.txt) {json}", stdout.Trim());

        // a game archive that can't be read: nothing unnamed was found, but there may be something
        File.WriteAllBytes(Path.Combine(game, "Data", "Starfield - Meshes01.ba2"), [1, 2, 3]);
        (code, stdout, stderr) = ExeTests.RunSplit("triage", mod, "--game", game, "--out", dir, "--fail-on-replaced", names, "--quiet");
        Assert.True(code == 1, stdout + stderr);
        Assert.StartsWith("RESULT: NOT CHECKED (", stdout);
    }

    [Fact]
    public void Triage_refuses_a_names_file_it_cannot_use_before_it_writes_anything()
    {
        using var s = new Sandbox();
        var (game, mod, names, dir) = Setup(s, "x");
        void Refused(string message, string input, string file)
        {
            var (code, stdout, stderr) = ExeTests.RunSplit("triage", input, "--game", game, "--out", dir, "--fail-on-replaced", file);
            Assert.True(code == 2, stdout + stderr);
            Assert.Contains(message, stderr);
            Assert.StartsWith("RESULT: NO REPORT (", ExeTests.ResultLine(stdout));
        }
        Refused("Give a text file that names the game files", mod, Path.Combine(s.Dir, "nowhere.txt"));
        var plugin = Path.Combine(mod, "ExampleMod.esm");
        File.WriteAllText(plugin, "x");
        Refused("Give the mod's download or folder", plugin, names);
        Assert.False(Directory.Exists(dir));
        // an earlier run's report names every replaced file, and this run would write over it
        Directory.CreateDirectory(dir);
        var old = Path.Combine(dir, "ExampleMod-triage.txt");
        File.WriteAllText(old, "earlier");
        Refused("this run writes its report to that file", mod, old);
        Assert.Equal("earlier", File.ReadAllText(old));
        // and the log never goes over it either
        var (logCode, logOut, logError) = ExeTests.RunSplit("triage", mod, "--game", game, "--out", dir, "--fail-on-replaced", names, "--log", names);
        Assert.True(logCode == 2, logOut + logError);
        Assert.Equal("x", File.ReadAllText(names));
    }
}
