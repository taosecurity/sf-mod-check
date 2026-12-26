// asset-use: the files a made-up plugin names and where they are, and the mod files nothing names.
using System.Text;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Starfield.Assets;
using SfModCheck;
using Xunit;

namespace SfModCheck.Tests;

public class AssetUseTests
{
    static readonly byte[] Any = [1, 2, 3, 4];

    /// <summary>A made-up mod folder with the plugin, and a game folder whose Data holds a Starfield.esm (by name only)
    /// and one game archive.</summary>
    sealed class Mod : IDisposable
    {
        public readonly World W = new();
        public string Root => W.Sub("mod");
        public string Data => W.Sub(Path.Combine("game", "Data"));
        public string Plugin = "";

        public Mod(Action<StarfieldMod>? breakIt = null, params string[] gameFiles)
        {
            var built = W.Build("modx", breakIt);
            Plugin = Path.Combine(Root, "modx.esm");
            File.Move(built, Plugin);
            File.WriteAllBytes(Path.Combine(Data, "Starfield.esm"), Any);
            File.WriteAllBytes(Path.Combine(Data, "Starfield - Meshes.ba2"),
                TriageScriptsTests.Ba2(gameFiles.Append(@"meshes\game\a.nif").Select(f => (f, Any, false)).ToArray()));
        }

        public void Pack(params (string Name, byte[] Data)[] files) =>
            File.WriteAllBytes(Path.Combine(Root, "modx - Main.ba2"), TriageScriptsTests.Ba2(files.Select(f => (f.Name, f.Data, false)).ToArray()));

        public void Loose(string dir, string rel, byte[]? data = null)
        {
            var p = Path.Combine(dir, rel.Replace('\\', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, data ?? Any);
        }

        public AssetUseResult Run(Func<AssetUseSettings, AssetUseSettings>? change = null)
        {
            var s = new AssetUseSettings(Plugin, Data) { MastersDirs = [W.Dir] };
            return AssetUse.Run(change?.Invoke(s) ?? s);
        }

        public void Dispose() => W.Dispose();
    }

    static void Model(StarfieldMod m, string name, string path)
    {
        var x = m.MiscItems.AddNew(name);
        x.Model = new Model { File = new AssetLink<StarfieldModelAssetType>(path) };
    }

    /// <summary>A .nif whose one BSGeometry block names these geometry files.</summary>
    static byte[] Nif(params string[] geometry) => MeshFilesTests.Nif([("BSGeometry", MeshFilesTests.Geometry(0, 0, geometry))]);

    static UnusedAsset[] Unused(AssetUseResult r, string path) => r.Unused.Where(u => u.Path == path).ToArray();

    static NamedAsset Named(AssetUseResult r, string path) => Assert.Single(r.Named, n => n.Path == path);

    /// <summary>0.38.0 reads past a component Mutagen doesn't know. Without that, the ship's record stops the read of its whole group.</summary>
    [Theory]
    [InlineData("BGSCustomShipForm")]
    [InlineData("BejMadeUp_Component")]
    public void A_record_with_a_component_Mutagen_doesnt_know_is_read(string component)
    {
        using var m = new Mod(p =>
        {
            Model(p, "SFM_Crate", "mine\\crate.nif");
            var ship = p.GenericBaseForms.AddNew("SFM_Ship");
            ship.Components.Add(new FullNameComponent { Name = "Made-up ship" });
            ship.VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [new ScriptEntry { Name = "SFM_ShipScript" }] };
        });
        UnknownComponentTests.Put(m.Plugin, component);
        m.Pack((@"meshes\mine\crate.nif", Nif()), (@"meshes\mine\old.nif", Nif()));
        var r = m.Run();
        Assert.Null(r.Error);
        Assert.DoesNotContain(r.NotChecked, n => n.Contains("couldn't all be read"));
        Assert.Empty(r.NotJudged);
        Assert.Equal("archive", Named(r, @"meshes\mine\crate.nif").Place);
        Assert.Single(Unused(r, @"meshes\mine\old.nif"));
    }

    [Fact]
    public void A_named_model_is_listed_with_its_record_and_where_it_is()
    {
        using var m = new Mod(p =>
        {
            Model(p, "SFM_Loose", "mine\\loose.nif");
            Model(p, "SFM_Packed", "mine\\packed.nif");
            Model(p, "SFM_Game", "game\\a.nif");
            Model(p, "SFM_Gone", "mine\\gone.nif");
        });
        m.Pack((@"meshes\mine\packed.nif", Nif()));
        m.Loose(m.Root, @"meshes\mine\loose.nif", Nif());
        var r = m.Run();
        Assert.Null(r.Error);
        Assert.Equal("loose", Named(r, @"meshes\mine\loose.nif").Place);
        var packed = Named(r, @"meshes\mine\packed.nif");
        Assert.Equal(("archive", "modx - Main.ba2"), (packed.Place, packed.Where));
        Assert.Contains("SFM_Packed", Assert.Single(packed.Users));
        Assert.Equal(("game", "Starfield - Meshes.ba2"), (Named(r, @"meshes\game\a.nif").Place, Named(r, @"meshes\game\a.nif").Where));
        Assert.Equal("missing", Named(r, @"meshes\mine\gone.nif").Place);
        Assert.Equal(1, r.Missing);
        Assert.Empty(r.Unused);
        Assert.Empty(r.NotChecked);
        Assert.Equal(1, r.ExitCode);
    }

    [Fact]
    public void A_model_in_a_field_mutagen_has_no_asset_link_for_is_listed_too()
    {
        using var m = new Mod(p =>
        {
            p.Furniture.AddNew("SFM_Chair").MarkerModel = "Markers\\mine\\sit.nif";
            Model(p, "SFM_Body", "mine\\body.nif");
        });
        m.Pack((@"meshes\mine\body.nif", Nif()));
        var r = m.Run();
        Assert.Equal(2, r.Named.Count);
        Assert.Single(Named(r, @"meshes\mine\body.nif").Users);   // both readers name the record the same way
        var marker = Named(r, @"meshes\markers\mine\sit.nif");
        Assert.Equal("missing", marker.Place);
        Assert.Matches(@"^SFM_Chair \[FURN:[0-9A-F]{6}:modx\.esm\]$", Assert.Single(marker.Users));
        Assert.DoesNotContain(r.Notes, n => n.Contains("overrides"));
    }

    [Fact]
    public void A_missing_model_of_an_override_gets_a_note_that_the_master_may_name_it_too()
    {
        using var m = new Mod();
        var o = new MiscItem(new FormKey("TestFull.esm", 0x9ab), StarfieldRelease.Starfield) { EditorID = "TF_Thing", Model = new Model { File = new AssetLink<StarfieldModelAssetType>("full\\gone.nif") } };
        File.Delete(m.Plugin);
        File.Move(m.W.Build("modx", p => p.MiscItems.Add(o)), m.Plugin);
        var r = m.Run();
        Assert.Equal("TF_Thing [MISC:0009AB:TestFull.esm]", Assert.Single(Named(r, @"meshes\full\gone.nif").Users));
        Assert.Contains(r.Notes, n => n.StartsWith("1 missing model is named only by the plugin's overrides of a master's records"));
    }

    [Fact]
    public void A_group_with_the_wrong_label_hides_no_text_so_it_isnt_a_thing_not_checked()
    {
        using var m = new Mod();
        var d = File.ReadAllBytes(m.Plugin);
        var at = Enumerable.Range(0, d.Length - 24).Single(i => d.AsSpan(i, 4).SequenceEqual("GRUP"u8) && BitConverter.ToInt32(d, i + 12) == 10);
        // a quest children group that names its quest as a full plugin's record (one full master), which Mutagen reads
        BitConverter.GetBytes(0x01000000 | BitConverter.ToInt32(d, at + 8) & 0xFFF).CopyTo(d, at + 8);
        File.WriteAllBytes(m.Plugin, d);
        Assert.Empty(m.Run().NotChecked);
    }

    [Fact]
    public void A_facebones_mesh_is_used_with_the_mesh_it_belongs_to()
    {
        using var m = new Mod(p => Model(p, "SFM_Hat", "mine\\hat.nif"));
        m.Pack((@"meshes\mine\hat.nif", Nif()), (@"meshes\mine\hat_facebones.nif", Nif(@"ab\face")), (@"geometries\ab\face.mesh", Any),
               (@"meshes\mine\old.nif", Nif()), (@"meshes\mine\old_facebones.nif", Nif()));
        var r = m.Run();
        Assert.Equal(new[] { @"meshes\mine\old.nif", @"meshes\mine\old_facebones.nif" }, r.Unused.Select(u => u.Path).ToArray());
        Assert.Contains(@"with meshes\mine\old.nif", r.Unused[1].Why);
        Assert.Equal((2, 1), (r.UsedByName, r.UsedByGameRule));
    }

    [Theory]
    [InlineData(@"particles\modx.esm\spark.psfx")]
    [InlineData(@"particles\modx.esm\output.blob")]
    public void A_mesh_that_a_particle_file_names_is_used(string file)
    {
        var particles = Encoding.ASCII.GetBytes("\u0001\0\0\0\u0025\0data/meshes/mine/stone.nif\0l");
        using var m = new Mod();
        m.Pack((file, particles), (@"meshes\mine\stone.nif", Nif()));
        Assert.Empty(m.Run().Unused);
        using var loose = new Mod();
        loose.Loose(loose.Root, file, particles);
        loose.Loose(loose.Root, @"meshes\mine\stone.nif", Nif());
        Assert.Empty(loose.Run().Unused);
    }

    [Fact]
    public void Meshes_and_geometry_nothing_names_are_listed_and_named_ones_are_not()
    {
        using var m = new Mod(p => Model(p, "SFM_Body", "mine\\body.nif"));
        m.Pack((@"meshes\mine\body.nif", Nif(@"ab\used")), (@"meshes\mine\old.nif", Nif(@"ab\onlyold")),
               (@"geometries\ab\used.mesh", Any), (@"geometries\ab\onlyold.mesh", Any), (@"geometries\ab\nobody.mesh", Any),
               (@"textures\mine\x.dds", Any));
        var r = m.Run();
        Assert.Equal(new[] { @"geometries\ab\nobody.mesh", @"geometries\ab\onlyold.mesh", @"meshes\mine\old.nif" },
            r.Unused.Select(u => u.Path).Order(StringComparer.Ordinal).ToArray());
        Assert.Contains(@"only meshes\mine\old.nif names it", Assert.Single(Unused(r, @"geometries\ab\onlyold.mesh")).Why);
        Assert.Equal(5, r.ModFiles);   // the texture isn't looked at
        Assert.Equal(1, r.ExitCode);
    }

    [Fact]
    public void A_file_that_replaces_a_game_file_is_used_by_definition()
    {
        using var m = new Mod(null, @"meshes\ship\hull.nif");
        m.Pack((@"meshes\ship\hull.nif", Nif()));
        var r = m.Run();
        Assert.Empty(r.Unused);
        Assert.Equal(1, r.Replaces);
        Assert.Equal(0, r.ExitCode);
    }

    [Fact]
    public void A_name_in_a_script_or_in_the_plugins_stored_text_counts()
    {
        using var m = new Mod(p =>
        {
            var x = p.MiscItems.AddNew("SFM_Text");
            x.VirtualMachineAdapter = new VirtualMachineAdapter
            {
                Scripts = { new ScriptEntry { Name = "SfmTest:Spawner", Properties = { new ScriptStringProperty { Name = "Path", Data = "Meshes\\mine\\fromprop.nif" } } } },
            };
        });
        var pex = PexBytes.Build([new PObj("SfmTest:Spawner", "ObjectReference",
            Vars: [("a", "String", PV.Str("meshes\\mine\\fromscript.nif")), ("b", "String", PV.Str("meshes\\mine\\parts\\"))])]);
        m.Pack((@"scripts\sfmtest\spawner.pex", pex), (@"meshes\mine\fromprop.nif", Nif()), (@"meshes\mine\fromscript.nif", Nif()),
               (@"meshes\mine\parts\part1.nif", Nif()));
        var r = m.Run();
        Assert.Empty(r.Unused);
        var left = Assert.Single(r.NotJudged);
        Assert.Equal(@"meshes\mine\parts\part1.nif", left.Path);
        Assert.Contains("so it could build this name", left.Why);
        Assert.Contains(r.Notes, n => n.Contains(@"meshes\mine\parts\"));
    }

    [Fact]
    public void A_script_that_cant_be_read_to_its_end_still_gives_its_text()
    {
        using var m = new Mod();
        var pex = PexBytes.Build([new PObj("SfmTest:Spawner", "ObjectReference", Vars: [("a", "String", PV.Str("meshes\\mine\\stone.nif"))])]);
        m.Pack((@"scripts\sfmtest\spawner.pex", pex[..^6]), (@"meshes\mine\stone.nif", Nif()));
        var r = m.Run();
        Assert.Empty(r.Unused);
        Assert.Empty(r.NotChecked);
    }

    [Fact]
    public void A_body_parts_node_name_isnt_a_model_path()
    {
        using var m = new Mod(p => p.Furniture.AddNew("SFM_Node").MarkerModel = "BASE meshes\\mine\\bone.nif");
        Assert.Empty(m.Run().Named);
    }

    /// <summary>A voiced line (file number 01 00abcd) that only the NPC SFM_Speaker says.</summary>
    static void Voiced(StarfieldMod p)
    {
        var vt = p.VoiceTypes.AddNew("SfmVoice");
        var npc = p.Npcs.AddNew("SFM_Speaker");
        npc.Voice.SetTo(vt);
        var info = p.Quests.First().DialogTopics.First().Responses.First();
        info.Responses[0].WEMFile = 0x0100ABCD;
        var who = new GetIsIDConditionData();
        who.FirstParameter.Link.SetTo(npc.FormKey);
        info.Conditions.Add(new ConditionFloat { Data = who, ComparisonValue = 1 });
    }

    const string V = @"sound\voice\modx.esm\";

    [Fact]
    public void Voice_files_of_no_line_and_of_the_wrong_voice_type_are_listed()
    {
        using var m = new Mod(Voiced);
        m.Pack((V + @"sfmvoice\0000abcd.wem", Any), (V + @"sfmvoice\0000abcd.ffxanim", Any),
               (V + @"sfmvoice\00001111.wem", Any), (V + @"sfmvoice\00001111.ffxanim", Any), (V + @"othervoice\0000abcd.wem", Any));
        var r = m.Run();
        var named = Named(r, V + @"sfmvoice\0000abcd.wem");
        Assert.Equal(("archive", false), (named.Place, named.NoLip));
        Assert.Contains("SFM_Info", Assert.Single(named.Users));
        Assert.Equal(new[] { V + @"othervoice\0000abcd.wem", V + @"sfmvoice\00001111.ffxanim", V + @"sfmvoice\00001111.wem" },
            r.Unused.Select(u => u.Path).Order(StringComparer.Ordinal).ToArray());
        Assert.Contains("name only sfmvoice", Assert.Single(Unused(r, V + @"othervoice\0000abcd.wem")).Why);
        Assert.Contains("no line of the plugin", Assert.Single(Unused(r, V + @"sfmvoice\00001111.wem")).Why);
    }

    [Fact]
    public void A_missing_voice_file_is_listed_as_missing()
    {
        using var m = new Mod(Voiced);
        var r = m.Run();
        Assert.Equal("missing", Named(r, V + @"sfmvoice\0000abcd.wem").Place);
        Assert.Contains(r.Notes, n => n.Contains("its dialogue is silent, subtitles only"));
    }

    [Fact]
    public void A_line_with_no_voice_type_takes_any_folder_and_an_or_condition_limits_nothing()
    {
        using var m = new Mod(p =>
        {
            var info = p.Quests.First().DialogTopics.First().Responses.First();
            info.Responses[0].WEMFile = 0x0100ABCD;
        });
        m.Pack((V + @"anyvoice\0000abcd.wem", Any));
        var r = m.Run();
        Assert.Equal("archive", Named(r, V + @"anyvoice\0000abcd.wem").Place);
        Assert.True(Named(r, V + @"anyvoice\0000abcd.wem").NoLip);
        Assert.Empty(r.Unused);

        using var o = new Mod(p =>
        {
            Voiced(p);
            var c = p.Quests.First().DialogTopics.First().Responses.First().Conditions.Last();
            c.Flags |= Condition.Flag.OR;
        });
        o.Pack((V + @"sfmvoice\0000abcd.wem", Any), (V + @"othervoice\0000abcd.wem", Any));
        Assert.Empty(o.Run().Unused);
    }

    [Fact]
    public void Face_geometry_is_found_by_the_npcs_formid()
    {
        uint id = 0;
        using var m = new Mod(p => id = p.Npcs.AddNew("SFM_Face").FormKey.ID);
        const string faces = @"meshes\actors\character\facegendata\facegeom\modx.esm\";
        var mine = faces + $"{id:x8}.nif";
        var nobody = faces + $"{id + 7:x8}.nif";
        m.Pack((mine, Nif()), (nobody, Nif()));
        var r = m.Run();
        Assert.Equal(nobody, Assert.Single(r.Unused).Path);
        Assert.Contains("no NPC with this FormID", r.Unused[0].Why);
        Assert.Equal(1, r.UsedByGameRule);
    }

    [Fact]
    public void A_folder_named_for_a_plugin_that_isnt_a_master_is_not_judged_and_a_masters_is()
    {
        using var m = new Mod(Voiced);
        m.Pack((@"sound\voice\stranger.esm\sfmvoice\00000001.wem", Any), (@"sound\voice\testfull.esm\sfmvoice\00000001.wem", Any));
        var r = m.Run();
        Assert.Single(r.NotJudged);
        Assert.Contains("stranger.esm", r.NotJudged[0].Why);
        Assert.Contains("no line of testfull.esm", Assert.Single(r.Unused).Why);
    }

    [Fact]
    public void In_a_data_folder_only_the_plugins_own_loose_folders_count_as_the_mods()
    {
        using var m = new Mod(Voiced);
        var inData = Path.Combine(m.Data, "modx.esm");
        File.Move(m.Plugin, inData);
        m.Plugin = inData;
        m.Loose(m.Data, V + @"sfmvoice\00001111.wem");
        m.Loose(m.Data, @"meshes\othermod\thing.nif", Nif());
        var r = m.Run();
        Assert.Equal(V + @"sfmvoice\00001111.wem", Assert.Single(r.Unused).Path);
        Assert.Contains(r.Notes, n => n.Contains("--mod-folder"));
        // given as the mod's own folder, the rest is looked at too
        var all = m.Run(s => s with { ModFolders = [m.Data] });
        Assert.Contains(all.Unused, u => u.Path == @"meshes\othermod\thing.nif");
    }

    [Fact]
    public void A_mod_folders_loose_files_are_found_and_looked_at()
    {
        using var m = new Mod(p => Model(p, "SFM_Body", "mine\\body.nif"));
        var work = m.W.Sub("work");
        m.Loose(work, @"meshes\mine\body.nif", Nif());
        m.Loose(work, @"meshes\mine\extra.nif", Nif());
        var r = m.Run(s => s with { ModFolders = [work] });
        Assert.Equal("loose", Named(r, @"meshes\mine\body.nif").Place);
        Assert.Equal(@"meshes\mine\extra.nif", Assert.Single(r.Unused).Path);
    }

    [Fact]
    public void A_damaged_plugin_cant_run_and_says_which()
    {
        using var m = new Mod();
        File.WriteAllBytes(m.Plugin, Any);
        var r = m.Run();
        Assert.Contains("modx.esm", r.Error);
        Assert.Equal(2, r.ExitCode);
    }

    [Fact]
    public void Every_copy_of_a_mesh_is_read()
    {
        using var m = new Mod(p => Model(p, "SFM_Body", "mine\\body.nif"));
        m.Pack((@"meshes\mine\body.nif", Nif(@"ab\old")), (@"geometries\ab\old.mesh", Any), (@"geometries\ab\new.mesh", Any));
        m.Loose(m.Root, @"meshes\mine\body.nif", Nif(@"ab\new"));
        Assert.Empty(m.Run().Unused);
    }

    [Fact]
    public void A_file_both_loose_and_packed_gets_a_note_unless_an_ini_lets_loose_files_win()
    {
        using var m = new Mod(p => { Model(p, "SFM_Body", "mine\\body.nif"); Model(p, "SFM_Hat", "mine\\hat.nif"); });
        m.Pack((@"meshes\mine\body.nif", Nif()));
        m.Loose(m.Root, @"meshes\mine\body.nif", Nif());
        m.Loose(m.Root, @"meshes\mine\hat.nif", Nif());
        var ini = Path.Combine(m.W.Dir, "loose.ini");
        File.WriteAllText(ini, "[Archive]\nbInvalidateOlderFiles=0\nsResourceDataDirsFinal=\n");
        Assert.Contains(m.Run(s => s with { Inis = [ini] }).Notes, n => n.StartsWith("1 named file is both loose and in a loaded archive"));
        File.WriteAllText(ini, "[Archive]\nbInvalidateOlderFiles=1\nsResourceDataDirsFinal=\n");
        Assert.DoesNotContain(m.Run(s => s with { Inis = [ini] }).Notes, n => n.Contains("both loose"));
    }

    [Fact]
    public void A_file_that_replaces_a_masters_file_is_used()
    {
        using var m = new Mod();
        File.WriteAllBytes(Path.Combine(m.W.Dir, "TestFull - Main.ba2"), TriageScriptsTests.Ba2((@"meshes\full\gun.nif", Any, false)));
        m.Pack((@"meshes\full\gun.nif", Nif()));
        var r = m.Run();
        Assert.Empty(r.Unused);
        Assert.Equal(1, r.Replaces);
    }

    [Fact]
    public void An_installed_copy_of_the_mod_is_not_a_file_it_replaces()
    {
        using var m = new Mod();
        File.WriteAllBytes(Path.Combine(m.Data, "modx - Main.ba2"), TriageScriptsTests.Ba2((@"meshes\mine\old.nif", Any, false)));
        m.Loose(m.Root, @"meshes\mine\old.nif", Nif());
        var r = m.Run();
        Assert.Equal(@"meshes\mine\old.nif", Assert.Single(r.Unused).Path);
        Assert.Contains(r.Notes, n => n.Contains("installed copy"));
    }

    [Fact]
    public void A_voice_file_outside_a_voice_type_folder_doesnt_satisfy_a_line()
    {
        using var m = new Mod(p => p.Quests.First().DialogTopics.First().Responses.First().Responses[0].WEMFile = 0x0100ABCD);
        m.Pack((V + "0000abcd.wem", Any));
        var r = m.Run();
        Assert.Equal(1, r.Missing);
        Assert.Single(r.Unused);
    }

    [Fact]
    public void A_mesh_that_only_names_itself_is_unused()
    {
        using var m = new Mod();
        m.Pack((@"meshes\mine\old.nif", MeshFilesTests.Nif([], @"meshes\mine\old.nif")));
        Assert.Equal(@"meshes\mine\old.nif", Assert.Single(m.Run().Unused).Path);
    }

    [Theory]
    [InlineData(@"{""m"": ""meshes\\mine\\a.nif""}", @"meshes\mine\a.nif")]
    [InlineData(@"ShipMeshes\wing.nif", @"meshes\shipmeshes\wing.nif")]
    [InlineData(@"5meshes\mine\a.nif", @"meshes\mine\a.nif")]
    public void Path_text_is_read_as_the_file_it_names(string text, string file)
    {
        var m = new AssetUse.Mentions();
        m.Scan(Encoding.ASCII.GetBytes(text), "t");
        Assert.True(m.Names(file, "x"));
    }

    [Fact]
    public void Geometry_of_a_mesh_that_isnt_judged_isnt_judged_either()
    {
        using var m = new Mod();
        m.Pack((@"meshes\actors\character\facegendata\facegeom\stranger.esm\00000800.nif", Nif(@"ab\face")), (@"geometries\ab\face.mesh", Any));
        var r = m.Run();
        Assert.Empty(r.Unused);
        Assert.Equal(2, r.NotJudged.Count);
    }

    [Fact]
    public void Archives_in_a_mod_folder_are_said_to_be_unread()
    {
        using var m = new Mod();
        var work = m.W.Sub("work");
        File.WriteAllBytes(Path.Combine(work, "modx - Main.ba2"), TriageScriptsTests.Ba2((@"meshes\mine\a.nif", Any, false)));
        Assert.Contains(m.Run(s => s with { ModFolders = [work] }).NotChecked, x => x.Contains("weren't read"));
    }

    [Fact]
    public void Letter_case_in_folder_file_and_archive_names_makes_no_difference()
    {
        using var m = new Mod(p => { Voiced(p); Model(p, "SFM_Body", "MINE\\Body.NIF"); Model(p, "SFM_Hat", "Mine\\Hat.nif"); });
        File.WriteAllBytes(Path.Combine(m.Root, "MODX - MAIN.BA2"), TriageScriptsTests.Ba2((@"Meshes\Mine\Body.nif", Nif(@"AB\Used"), false), (@"Geometries\AB\Used.mesh", Any, false)));
        m.Loose(m.Root, @"Sound\Voice\ModX.esm\SfmVoice\0000ABCD.wem");
        m.Loose(m.Root, @"Sound\Voice\ModX.esm\SfmVoice\0000ABCD.FFXANIM");
        m.Loose(m.Root, @"Meshes\Mine\Hat.nif", Nif());
        m.Loose(m.Root, @"Meshes\Mine\Old.nif", Nif());
        var work = m.W.Sub("work");
        File.WriteAllBytes(Path.Combine(work, "ModX - Extra.BA2"), TriageScriptsTests.Ba2((@"meshes\mine\a.nif", Any, false)));
        var r = m.Run(s => s with { ModFolders = [work] });
        Assert.Equal(0, r.Missing);
        Assert.Equal(("archive", "MODX - MAIN.BA2"), (Named(r, @"meshes\mine\body.nif").Place, Named(r, @"meshes\mine\body.nif").Where));
        Assert.Equal("loose", Named(r, @"meshes\mine\hat.nif").Place);
        Assert.Equal(("loose", false), (Named(r, V + @"sfmvoice\0000abcd.wem").Place, Named(r, V + @"sfmvoice\0000abcd.wem").NoLip));
        Assert.Equal(@"meshes\mine\old.nif", Assert.Single(r.Unused).Path);
        Assert.Contains("weren't read: only those beside the plugin are", Assert.Single(r.NotChecked));
    }

    [Fact]
    public void An_unreadable_mesh_is_not_checked_and_the_result_never_looks_clean()
    {
        using var m = new Mod(p => Model(p, "SFM_Bad", "mine\\bad.nif"));
        m.Pack((@"meshes\mine\bad.nif", Any));
        var r = m.Run();
        Assert.Contains(r.NotChecked, x => x.Contains(@"meshes\mine\bad.nif"));
        Assert.Empty(r.Unused);
        Assert.Equal(1, r.ExitCode);
        var w = new StringWriter();
        AssetUse.WriteText(w, r);
        Assert.Contains("1 thing not checked, so the lists may be incomplete", w.ToString());
    }

    [Fact]
    public void Without_the_games_archives_it_says_replacements_cant_be_told()
    {
        using var m = new Mod();
        File.Delete(Path.Combine(m.Data, "Starfield - Meshes.ba2"));
        var r = m.Run();
        Assert.Contains(r.NotChecked, x => x.Contains("replaces a game file"));
        Assert.Equal(1, r.ExitCode);
    }

    [Fact]
    public void A_missing_plugin_or_master_cant_run()
    {
        using var m = new Mod();
        var gone = m.Run(s => s with { Plugin = Path.Combine(m.Root, "nothing.esm") });
        Assert.Contains("there is no plugin file", gone.Error);
        Assert.Equal(2, gone.ExitCode);
        var nomaster = m.Run(s => s with { MastersDirs = [] });
        Assert.Contains("isn't installed", nomaster.Error);
        var w = new StringWriter();
        AssetUse.WriteText(w, nomaster);
        Assert.StartsWith("RESULT: CANNOT CHECK", w.ToString());
        Assert.Contains("\"cannot run\"", AssetUse.Json(nomaster, "0"));
    }

    [Fact]
    public void Writers_cut_long_lists_keep_missing_first_and_escape_outside_text()
    {
        var r = new AssetUseResult { Plugin = "x.esm", ModFiles = 2 };
        r.Named.Add(new NamedAsset("model", @"meshes\a.nif", "loose", @"c:\a", ["A"]));
        r.Named.Add(new NamedAsset("model", @"meshes\z.nif", "missing", null, ["B\u001b[2J"]));
        r.Unused.Add(new UnusedAsset("mesh", "meshes\\b\r.nif", "x - Main.ba2", "why"));
        r.Unused.Add(new UnusedAsset("mesh", @"meshes\c.nif", "x - Main.ba2", "why"));
        var w = new StringWriter();
        AssetUse.WriteText(w, r, 1);
        var text = w.ToString();
        Assert.Contains(@"MISSING meshes\z.nif", text);
        Assert.DoesNotContain(@"meshes\a.nif", text);
        Assert.Contains("... and 1 more (--max 0 lists them all)", text);
        Assert.False(text.Contains('\u001b'));
        Assert.DoesNotContain("meshes\\b\r.nif", text);
        Assert.Contains("RESULT: 2 named files (1 missing); 2 files of the mod with nothing found that names them", text);
        Assert.Contains("safe to delete", text);
        var json = System.Text.Json.JsonDocument.Parse(AssetUse.Json(r, "0", 1)).RootElement;
        Assert.Equal(2, json.GetProperty("unusedTotal").GetInt32());
        Assert.Equal(1, json.GetProperty("unused").GetArrayLength());
        Assert.Equal(1, json.GetProperty("missing").GetInt32());
    }

    /// <summary>A plugin of this style with no master and one NPC with this ID, in place of the mod's own.</summary>
    static void OneNpc(Mod m, PluginStyle style, uint id)
    {
        var p = BuildKit.Plugin.New("modx.esm", style, "test", "made-up");
        p.Npcs.Add(new Npc(new FormKey(p.ModKey, id), StarfieldRelease.Starfield) { EditorID = "SFM_Face" });
        File.Delete(m.Plugin);
        using var g = new GameData(m.W.Dir);
        PluginWriter.Write(p, m.Root, g, new WriteOptions { GapCheck = false, FixEffects = false });
    }

    [Theory]
    [InlineData(PluginStyle.Full, 0x012345u, "00012345", "00012346")]
    [InlineData(PluginStyle.Full, 0x000801u, "00000801", "00000802")]
    [InlineData(PluginStyle.Medium, 0x0961u, "00010961", "00010962")]   // as medium creations name them: any third byte
    [InlineData(PluginStyle.Medium, 0x0961u, "00000961", "00000962")]
    [InlineData(PluginStyle.Medium, 0x1234u, "00011234", "00011235")]
    [InlineData(PluginStyle.Light, 0x0801u, "00000801", "00000802")]
    public void Face_files_of_full_medium_and_light_plugins_are_found_by_number(PluginStyle style, uint npc, string mine, string nobody)
    {
        using var m = new Mod();
        OneNpc(m, style, npc);
        const string faces = @"meshes\actors\character\facegendata\facegeom\modx.esm\";
        m.Pack((faces + mine + ".nif", Nif()), (faces + nobody + ".nif", Nif()));
        var r = m.Run();
        Assert.Null(r.Error);
        Assert.Equal(faces + nobody + ".nif", Assert.Single(r.Unused).Path);
        Assert.Equal(1, r.UsedByGameRule);
        Assert.Contains(uint.Parse(mine, System.Globalization.NumberStyles.HexNumber), Assets.FaceNifIds(npc));   // the numbers release looks for
    }

    [Fact]
    public void A_file_that_isnt_judged_is_listed_with_the_reason_and_never_ends_with_0()
    {
        using var m = new Mod();
        m.Pack((@"sound\voice\oldname.esm\sfmvoice\00000001.wem", Any));
        var r = m.Run();
        Assert.Empty(r.Unused);
        Assert.Contains("oldname.esm, which isn't a master of the plugin", Assert.Single(r.NotJudged).Why);
        Assert.Equal(1, r.ExitCode);
        var w = new StringWriter();
        AssetUse.WriteText(w, r);
        Assert.Contains("Not judged (1)", w.ToString());
        Assert.EndsWith("0 files of the mod with nothing found that names them; 1 file not judged", w.ToString().TrimEnd());
        var json = System.Text.Json.JsonDocument.Parse(AssetUse.Json(r, "0")).RootElement;
        Assert.Equal(("attention", 1), (json.GetProperty("result").GetString(), json.GetProperty("notJudgedTotal").GetInt32()));
    }

    [Fact]
    public void A_model_named_inside_a_longer_field_is_counted_in_a_note()
    {
        using var m = new Mod(p =>
        {
            Model(p, "SFM_Body", "game\\a.nif");
            p.MiscItems.AddNew("SFM_Text").VirtualMachineAdapter = new VirtualMachineAdapter
            {
                Scripts = { new ScriptEntry { Name = "SfmTest:Spawner", Properties = { new ScriptStringProperty { Name = "Path", Data = "Meshes\\mine\\gone.nif" } } } },
            };
        });
        var r = m.Run();
        Assert.Equal(@"meshes\game\a.nif", Assert.Single(r.Named).Path);
        Assert.StartsWith("1 model is named only inside a longer block of data", Assert.Single(r.Notes, n => n.Contains("longer block")));
        Assert.Contains(r.Notes, n => n.EndsWith(@": meshes\mine\gone.nif"));
    }

    [Fact]
    public void A_facebones_mesh_for_a_hat_of_the_game_or_a_master_is_used_and_for_an_unknown_hat_not_judged()
    {
        using var m = new Mod(null, @"meshes\game\hat.nif");
        m.Loose(m.W.Dir, @"meshes\full\hat.nif", Nif());   // the master's folder
        m.Pack((@"meshes\game\hat_facebones.nif", Nif()), (@"meshes\full\hat_facebones.nif", Nif()), (@"meshes\who\hat_facebones.nif", Nif()));
        var r = m.Run();
        Assert.Empty(r.Unused);
        Assert.Equal(2, r.UsedByGameRule);
        Assert.Equal(@"meshes\who\hat_facebones.nif", Assert.Single(r.NotJudged).Path);
        Assert.Contains("isn't in the mod, the game or a master", r.NotJudged[0].Why);
    }

    [Fact]
    public void A_file_that_replaces_a_masters_loose_file_is_used()
    {
        using var m = new Mod();
        m.Loose(m.W.Dir, @"meshes\full\gun.nif", Nif());
        m.Pack((@"meshes\full\gun.nif", Nif(@"ab\gun")), (@"geometries\ab\gun.mesh", Any));
        var r = m.Run();
        Assert.Empty(r.Unused);
        Assert.Equal((1, 1), (r.Replaces, r.UsedByName));
    }

    [Fact]
    public void A_file_that_is_also_loose_beside_an_installed_copy_of_the_plugin_is_not_judged()
    {
        using var m = new Mod();
        File.Copy(m.Plugin, Path.Combine(m.Data, "modx.esm"));
        m.Loose(m.Data, @"meshes\mine\old.nif", Nif(@"ab\one"));   // the same size
        m.Loose(m.Root, @"meshes\mine\old.nif", Nif(@"ab\two"));
        m.Loose(m.Root, @"meshes\mine\older.nif", Nif());
        var r = m.Run();
        Assert.Equal(@"meshes\mine\older.nif", Assert.Single(r.Unused).Path);
        Assert.Contains("holds a different loose file with this name", Assert.Single(r.NotJudged).Why);
    }

    /// <summary>The mod in its own folder and, as a mod manager leaves it, the same files in Data.</summary>
    static void Deploy(Mod m)
    {
        foreach (var f in Directory.GetFiles(m.Root, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(m.Data, Path.GetRelativePath(m.Root, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_copy_that_a_mod_manager_put_into_data_is_the_mods_own_file(bool pluginInData)
    {
        using var m = new Mod(p => { Voiced(p); Model(p, "SFM_Body", "mine\\body.nif"); });
        m.Pack((@"meshes\mine\packed.nif", Nif()));
        m.Loose(m.Root, @"meshes\mine\body.nif", Nif());
        m.Loose(m.Root, @"meshes\mine\old.nif", Nif(@"ab\old"));
        m.Loose(m.Root, @"geometries\ab\old.mesh");
        m.Loose(m.Root, V + @"sfmvoice\0000abcd.wem");
        m.Loose(m.Root, V + @"sfmvoice\00001111.wem");
        Deploy(m);
        var r = m.Run(s => pluginInData ? s with { Plugin = Path.Combine(m.Data, "modx.esm"), ModFolders = [m.Root] } : s);
        Assert.Empty(r.NotJudged);
        Assert.Empty(r.NotChecked);   // the archive in the mod's folder is the one beside the plugin
        Assert.Equal(new[] { @"geometries\ab\old.mesh", @"meshes\mine\old.nif", @"meshes\mine\packed.nif", V + @"sfmvoice\00001111.wem" },
            r.Unused.Select(u => u.Path).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(6, r.ModFiles);
        Assert.DoesNotContain(r.Notes, n => n.Contains("Give the mod's own folder"));
    }

    [Fact]
    public void An_archive_in_the_mod_folder_that_differs_from_the_one_beside_the_plugin_is_said_to_be_unread()
    {
        using var m = new Mod();
        m.Pack((@"meshes\mine\a.nif", Nif()));
        Deploy(m);
        m.Pack((@"meshes\mine\b.nif", Nif()));
        var r = m.Run(s => s with { Plugin = Path.Combine(m.Data, "modx.esm"), ModFolders = [m.Root] });
        Assert.Contains("weren't read: only those beside the plugin are", Assert.Single(r.NotChecked));
    }

    [Fact]
    public void The_same_file_in_a_folder_without_the_plugin_is_still_a_masters_file()
    {
        using var m = new Mod();
        m.Loose(m.W.Dir, @"meshes\full\gun.nif", Nif());
        m.Loose(m.Root, @"meshes\full\gun.nif", Nif());
        var r = m.Run();
        Assert.Empty(r.Unused);
        Assert.Equal(1, r.Replaces);
    }

    static void MastersBeside(Mod m) { foreach (var f in Directory.GetFiles(m.W.Dir, "Test*.esm")) File.Copy(f, Path.Combine(m.Root, Path.GetFileName(f))); }

    static void Archive(string dir, string name, params (string Name, byte[] Data)[] files) =>
        File.WriteAllBytes(Path.Combine(dir, name), TriageScriptsTests.Ba2(files.Select(f => (f.Name, f.Data, false)).ToArray()));

    [Fact]
    public void A_master_beside_the_plugin_brings_its_archives()
    {
        using var m = new Mod(p => Model(p, "SFM_Gun", "full\\gun.nif"));
        MastersBeside(m);
        Archive(m.Root, "TestFull - Main.ba2", (@"meshes\full\gun.nif", Nif()), (@"meshes\full\hat.nif", Nif()));
        m.Pack((@"meshes\full\hat.nif", Nif()));
        var r = m.Run(s => s with { MastersDirs = [] });
        Assert.Equal(("archive", "TestFull - Main.ba2"), (Named(r, @"meshes\full\gun.nif").Place, Named(r, @"meshes\full\gun.nif").Where));
        Assert.Empty(r.Unused);
        Assert.Equal((1, 0), (r.Replaces, r.ExitCode));
    }

    [Fact]
    public void A_masters_archive_comes_from_the_folder_the_master_was_found_in()
    {
        using var m = new Mod(p => Model(p, "SFM_Gun", "full\\gun.nif"));
        var far = m.W.Sub("far");
        // the master is in far: an old archive beside the plugin, and one in an earlier folder, don't win over the one there
        foreach (var d in new[] { m.Root, m.W.Sub("near") }) Archive(d, "TestFull - Main.ba2", (@"meshes\full\old.nif", Nif()));
        Archive(far, "TestFull - Main.ba2", (@"meshes\full\gun.nif", Nif()));
        foreach (var f in Directory.GetFiles(m.W.Dir, "Test*.esm")) File.Copy(f, Path.Combine(far, Path.GetFileName(f)));
        Assert.Equal("archive", Named(m.Run(s => s with { MastersDirs = [m.W.Sub("near"), far] }), @"meshes\full\gun.nif").Place);
    }

    [Fact]
    public void An_archive_an_ini_lists_comes_from_data_before_the_plugins_folder()
    {
        using var m = new Mod(p => Model(p, "SFM_Gun", "extra\\gun.nif"));
        var ini = Path.Combine(m.W.Dir, "my.ini");
        File.WriteAllText(ini, "[Archive]\nsResourceArchiveList=Extra.ba2\n");
        Archive(m.Root, "Extra.ba2", (@"meshes\extra\old.nif", Nif()));
        Archive(m.Data, "Extra.ba2", (@"meshes\extra\gun.nif", Nif()));
        Assert.Equal("archive", Named(m.Run(s => s with { Inis = [ini] }), @"meshes\extra\gun.nif").Place);
    }

    [Fact]
    public void A_master_beside_the_plugin_still_finds_its_archives_in_data()
    {
        using var m = new Mod(p => Model(p, "SFM_Gun", "full\\gun.nif"));
        MastersBeside(m);
        Archive(m.Data, "TestFull - Main.ba2", (@"meshes\full\gun.nif", Nif()));
        Assert.Equal("archive", Named(m.Run(s => s with { MastersDirs = [] }), @"meshes\full\gun.nif").Place);
    }

    [Fact]
    public void The_archives_of_a_masters_own_master_are_read_and_a_missing_one_is_named()
    {
        using var m = new Mod();
        var p = Plugin.New("chain.esm", PluginStyle.Light, "test", "made-up plugin on TestMedium");
        Model(p, "SFM_Gun", "full\\gun.nif");
        p.MiscItems.First().Keywords = [m.W.MediumKw.ToLink<IKeywordGetter>()];
        using (var g = new GameData(m.W.Dir))
        {
            g.Open("TestMedium.esm");
            PluginWriter.Write(p, m.Root, g, new WriteOptions { GapCheck = false, FixEffects = false });
        }
        var chain = Path.Combine(m.Root, "chain.esm");
        Assert.Equal(["TestMedium.esm"], GameData.HeaderMasters(chain));
        Archive(m.W.Dir, "TestFull - Main.ba2", (@"meshes\full\gun.nif", Nif()));
        Assert.Equal("archive", Named(m.Run(s => s with { Plugin = chain }), @"meshes\full\gun.nif").Place);
        var alone = m.W.Sub("alone");
        File.Copy(Path.Combine(m.W.Dir, "TestMedium.esm"), Path.Combine(alone, "TestMedium.esm"));
        Assert.Contains("the master TestFull.esm, which TestMedium.esm needs, isn't installed", m.Run(s => s with { Plugin = chain, MastersDirs = [alone] }).Error);
    }

    [Fact]
    public void The_games_archives_beside_the_plugin_are_the_games()
    {
        using var m = new Mod(p => Model(p, "SFM_A", "game\\a.nif"));
        File.Move(Path.Combine(m.Data, "Starfield - Meshes.ba2"), Path.Combine(m.Root, "Starfield - Meshes.ba2"));
        File.Move(Path.Combine(m.Data, "Starfield.esm"), Path.Combine(m.Root, "Starfield.esm"));
        var r = m.Run();
        // Starfield.esm isn't a master here and isn't in Data, so nothing asks for its archives
        Assert.Contains(r.NotChecked, x => x.Contains("none of the game's archives were found"));
        File.Copy(Path.Combine(m.Root, "Starfield.esm"), Path.Combine(m.Data, "Starfield.esm"));
        r = m.Run();
        Assert.Equal("game", Named(r, @"meshes\game\a.nif").Place);
        Assert.Empty(r.NotChecked);
    }

    [Fact]
    public void Another_plugin_in_the_mods_folder_can_name_its_loose_files()
    {
        using var m = new Mod();
        var other = m.W.Build("other", p => Model(p, "SFM_Its", "mine\\its.nif"));
        File.Move(other, Path.Combine(m.Root, "other.esm"));
        m.Loose(m.Root, @"meshes\mine\its.nif", Nif(@"ab\its"));
        m.Loose(m.Root, @"geometries\ab\its.mesh");
        m.Loose(m.Root, @"meshes\mine\old.nif", Nif());
        Assert.Equal(@"meshes\mine\old.nif", Assert.Single(m.Run().Unused).Path);
        File.WriteAllBytes(Path.Combine(m.Root, "other.esm"), Any);
        var r = m.Run();
        Assert.Empty(r.Unused);
        Assert.Contains("other.esm couldn't be read", Assert.Single(r.NotChecked));
        Assert.Equal(2, r.NotJudged.Count(x => x.Kind == "mesh" && x.Why.Contains("other.esm couldn't be read")));
    }

    [Fact]
    public void A_voice_type_list_inside_the_conditions_list_counts()
    {
        using var m = new Mod(p =>
        {
            var (a, b) = (p.VoiceTypes.AddNew("SfmA"), p.VoiceTypes.AddNew("SfmB"));
            var (outer, inner) = (p.FormLists.AddNew("SFM_Outer"), p.FormLists.AddNew("SFM_Inner"));
            outer.Items.Add(a.ToLink<IStarfieldMajorRecordGetter>());
            outer.Items.Add(inner.ToLink<IStarfieldMajorRecordGetter>());
            inner.Items.Add(b.ToLink<IStarfieldMajorRecordGetter>());
            inner.Items.Add(outer.ToLink<IStarfieldMajorRecordGetter>());   // a list that holds itself again
            var info = p.Quests.First().DialogTopics.First().Responses.First();
            info.Responses[0].WEMFile = 0x0100ABCD;
            var who = new GetIsVoiceTypeConditionData();
            who.VoiceTypeOrList.Link.SetTo(outer.FormKey);
            info.Conditions.Add(new ConditionFloat { Data = who, ComparisonValue = 1 });
        });
        m.Pack((V + @"sfma\0000abcd.wem", Any), (V + @"sfmb\0000abcd.wem", Any), (V + @"sfmc\0000abcd.wem", Any));
        var r = m.Run();
        Assert.Equal(V + @"sfmc\0000abcd.wem", Assert.Single(r.Unused).Path);
        Assert.Equal(0, r.Missing);
    }

    [Theory]
    [InlineData(@"Actors\Mine\Human\Animations\Gun", @"meshes\actors\mine\human\characterassets\skeleton.nif", true)]
    [InlineData(@"Actors\Mine\Human\_1stPerson\Animations", @"meshes\actors\mine\human\characterassets\female\skeleton.nif", true)]
    [InlineData(@"Actors\Mine\Human\Animations\Gun", @"meshes\actors\mine\human\characterassets\body.nif", false)]
    [InlineData(@"Actors\Mine\Human\Animations\Gun", @"meshes\actors\mine\humanoid\characterassets\skeleton.nif", false)]
    public void A_skeleton_in_the_actor_folder_of_a_races_animations_is_not_judged(string animations, string file, bool open)
    {
        using var m = new Mod(p =>
        {
            var race = p.Races.AddNew("SFM_Race");
            race.Subgraphs.Add(new Subgraph { AnimationPaths = [animations] });
        });
        m.Pack((file, Nif()));
        var r = m.Run();
        Assert.Equal(open ? (0, 1) : (1, 0), (r.Unused.Count, r.NotJudged.Count));
        if (open) Assert.Contains("a race of the plugin has its animations in", r.NotJudged[0].Why);
    }

    [Fact]
    public void The_plugins_own_folder_given_as_mod_folder_with_a_separator_at_the_end_is_the_same_folder()
    {
        using var m = new Mod(p => Model(p, "SFM_Body", "mine\\body.nif"));
        m.Pack((@"meshes\mine\body.nif", Nif()));
        m.Loose(m.Root, @"meshes\mine\old.nif", Nif());
        var r = m.Run(s => s with { ModFolders = [m.Root + Path.DirectorySeparatorChar] });
        Assert.Empty(r.NotChecked);
        Assert.Single(r.Unused);
    }

    /// <summary>One mesh and one geometry file that nothing names, and a voice file of no line in the plugin's own folder.</summary>
    static readonly (string, byte[])[] Leftovers = [(@"meshes\mine\old.nif", Nif()), (@"geometries\ab\old.mesh", Any), (V + @"sfmvoice\00001111.wem", Any)];

    static void OnlyTheVoiceFileIsUnused(AssetUseResult r, string why)
    {
        Assert.Equal(V + @"sfmvoice\00001111.wem", Assert.Single(r.Unused).Path);
        Assert.Equal(new[] { @"geometries\ab\old.mesh", @"meshes\mine\old.nif" }, r.NotJudged.Select(u => u.Path).Order(StringComparer.Ordinal).ToArray());
        Assert.All(r.NotJudged, u => Assert.Contains(why, u.Why));
    }

    [Fact]
    public void Meshes_arent_called_unused_when_a_file_of_the_mod_couldnt_be_read()
    {
        using var m = new Mod(Voiced);
        m.Pack(Leftovers);
        File.WriteAllBytes(Path.Combine(m.Root, "modx - Extra.ba2"), Any);
        OnlyTheVoiceFileIsUnused(m.Run(), "modx - Extra.ba2 couldn't be read, and a file in it may name this one");
    }

    [Fact]
    public void Geometry_isnt_called_unused_when_a_meshs_geometry_names_couldnt_be_read()
    {
        using var m = new Mod(p => Model(p, "SFM_Bad", "mine\\bad.nif"));
        m.Pack((@"meshes\mine\bad.nif", Any), (@"geometries\ab\old.mesh", Any));
        var r = m.Run();
        Assert.Empty(r.Unused);
        Assert.Contains(@"the geometry names in meshes\mine\bad.nif couldn't be read", Assert.Single(r.NotJudged).Why);
    }

    [Fact]
    public void Meshes_arent_called_unused_when_a_masters_archive_couldnt_be_read()
    {
        using var m = new Mod(Voiced);
        m.Pack(Leftovers);
        File.WriteAllBytes(Path.Combine(m.W.Dir, "TestFull - Main.ba2"), Any);
        OnlyTheVoiceFileIsUnused(m.Run(), "TestFull - Main.ba2 of TestFull.esm couldn't be read");
        Assert.Single(m.Run().NotChecked);   // said once
    }

    /// <summary>A made-up plugin with modx.esm as a master, in a folder: its keyword list names modx's keyword.</summary>
    static string AddOn(Mod m, string name, string dir, Action<StarfieldMod>? more = null, params string[] masters)
    {
        var p = Plugin.New(name, PluginStyle.Light, "test", "made-up add-on");
        using var g = new GameData(m.Root, [m.W.Dir]);
        p.FormLists.AddNew("SFA_List").Items.Add(g.Open("modx.esm").Keywords.First().ToLink<IStarfieldMajorRecordGetter>());
        foreach (var x in masters) g.Open(x);
        more?.Invoke(p);
        PluginWriter.Write(p, dir, g, new WriteOptions { GapCheck = false, FixEffects = false });
        Assert.All(masters.Append("modx.esm"), x => Assert.Contains(x, GameData.HeaderMasters(Path.Combine(dir, name))));
        return Path.Combine(dir, name);
    }

    /// <summary>The main mod modx names hat.nif. The add-on ships a new hat with two geometry files, and a leftover.</summary>
    static string Replacer(Mod m, string dir)
    {
        m.Loose(m.Root, @"meshes\mine\hat.nif", Nif(@"ab\hat"));
        m.Loose(m.Root, @"geometries\ab\hat.mesh");
        m.Loose(dir, @"meshes\mine\hat.nif", Nif(@"ab\hat", @"ab\hat2"));
        m.Loose(dir, @"geometries\ab\hat.mesh", [9]);
        m.Loose(dir, @"geometries\ab\hat2.mesh");
        m.Loose(dir, @"meshes\add\old.nif", Nif(@"ab\old"));
        m.Loose(dir, @"geometries\ab\old.mesh");
        return AddOn(m, "addon.esm", dir);
    }

    static void CopyInto(string from, string to)
    {
        foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var at = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(at)!);
            File.Copy(f, at, true);
        }
    }

    [Theory]
    [InlineData("the main mod installed")]
    [InlineData("both installed")]
    [InlineData("both installed, the plugin in Data")]
    [InlineData("one build folder")]
    public void An_add_ons_replacement_is_used_by_the_main_mod_wherever_the_two_are(string layout)
    {
        using var m = new Mod(p => Model(p, "SFM_Hat", "mine\\hat.nif"));
        var dir = m.W.Sub("addon");
        var plugin = Replacer(m, dir);
        var folders = Array.Empty<string>();
        if (layout == "one build folder") { CopyInto(dir, m.Root); plugin = Path.Combine(m.Root, "addon.esm"); }
        else CopyInto(m.Root, m.Data);
        if (layout.StartsWith("both")) CopyInto(dir, m.Data);
        if (layout.EndsWith("Data")) { plugin = Path.Combine(m.Data, "addon.esm"); folders = [dir]; }
        var r = m.Run(s => s with { Plugin = plugin, ModFolders = folders });
        Assert.Equal(new[] { @"geometries\ab\old.mesh", @"meshes\add\old.nif" }, r.Unused.Select(u => u.Path).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { @"geometries\ab\hat.mesh", @"geometries\ab\hat2.mesh", @"meshes\mine\hat.nif" }, r.UsedByOthers.Select(u => u.Path).Order(StringComparer.Ordinal).ToArray());
        Assert.All(r.UsedByOthers, u => Assert.StartsWith("modx.esm uses", u.Why));
        Assert.Empty(r.NotJudged);
        Assert.Equal((5, 0, 0, 0), (r.ModFiles, r.UsedByName, r.UsedByGameRule, r.Replaces));
        var w = new StringWriter();
        AssetUse.WriteText(w, r);
        Assert.Contains("3 used by another plugin", w.ToString());
        Assert.Contains("meshes\\mine\\hat.nif [", w.ToString().Split("Used by another plugin (3)")[1]);
        Assert.Matches(@"Also asked: .*modx\.esm", w.ToString());
        Assert.Equal(3, JsonDocument.Parse(AssetUse.Json(r, "0")).RootElement.GetProperty("usedByOthersTotal").GetInt32());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_main_mods_geometry_replaced_without_its_mesh_is_used_when_the_mesh_is_found_and_else_not_judged(bool found)
    {
        using var m = new Mod(p => Model(p, "SFM_Hat", "mine\\hat.nif"));
        var dir = m.W.Sub("addon");
        m.Loose(dir, @"geometries\ab\hat.mesh");
        var plugin = AddOn(m, "addon.esm", dir);
        CopyInto(m.Root, m.Data);
        CopyInto(dir, m.Data);
        if (found) m.Loose(m.Data, @"meshes\mine\hat.nif", Nif(@"ab\hat"));
        var r = m.Run(s => s with { Plugin = plugin });
        Assert.Empty(r.Unused);
        if (found) Assert.Single(r.UsedByOthers);
        else Assert.Contains(@"modx.esm names meshes that weren't found (meshes\mine\hat.nif)", Assert.Single(r.NotJudged).Why);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_installed_add_ons_use_of_the_main_mods_files_counts(bool isMaster)
    {
        using var m = new Mod(Voiced);
        m.Loose(m.Root, @"meshes\mine\pole.nif", Nif(@"ab\pole"));
        m.Loose(m.Root, @"geometries\ab\pole.mesh");
        m.Loose(m.Root, @"geometries\ab\packed.mesh");
        Deploy(m);
        if (isMaster) AddOn(m, "addon.esm", m.Data, Uses);
        else File.Move(m.W.Build("addon", Uses), Path.Combine(m.Data, "addon.esm"));
        static void Uses(StarfieldMod p) { Model(p, "SFA_Pole", "mine\\pole.nif"); Model(p, "SFA_Own", "add\\own.nif"); }
        // a mesh in the add-on's archive names the third
        Archive(m.Data, "addon - Main.ba2", (@"meshes\add\own.nif", Nif(@"ab\packed")));
        var r = m.Run();
        // a mesh of the add-on's that nothing names uses nothing
        Archive(m.Data, "addon - Main.ba2", (@"meshes\add\own.nif", Nif()), (@"meshes\add\leftover.nif", Nif(@"ab\packed")));
        Assert.Equal(isMaster ? 1 : 3, m.Run().Unused.Count);
        Assert.Equal(isMaster ? 3 : 0, r.UsedByOthers.Count);
        Assert.Equal(isMaster ? 0 : 3, r.Unused.Count);   // a plugin that has nothing to do with the mod isn't asked
        Assert.Equal(isMaster ? ["TestFull.esm", "TestMedium.esm", "TestLight.esm", "addon.esm"] : ["TestFull.esm", "TestMedium.esm", "TestLight.esm"], r.Asked);
    }

    [Fact]
    public void Two_mods_that_share_a_file_the_one_that_doesnt_name_it_has_it_unused()
    {
        using var m = new Mod();
        m.Loose(m.Root, @"meshes\shared\pole.nif", Nif());
        Deploy(m);
        File.Move(m.W.Build("stranger", p => Model(p, "SFM_Pole", "shared\\pole.nif")), Path.Combine(m.Data, "stranger.esm"));
        Assert.Equal(@"meshes\shared\pole.nif", Assert.Single(m.Run().Unused).Path);
        // with the other mod's folder given, it is asked
        Assert.Equal("stranger.esm uses it", Assert.Single(m.Run(s => s with { MastersDirs = [m.W.Dir, Other()] }).UsedByOthers).Why);
        string Other() { var d = m.W.Sub("strange"); File.Copy(Path.Combine(m.Data, "stranger.esm"), Path.Combine(d, "stranger.esm"), true); return d; }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_archive_belongs_to_the_plugin_with_the_longest_name_that_fits(bool installed)
    {
        using var m = new Mod(p => Model(p, "SFM_Lamp", "mine\\lamp.nif"));
        var dir = installed ? m.Data : m.Root;
        m.Pack((@"meshes\mine\lamp.nif", Nif(@"ab\lamp")), (@"geometries\ab\lamp.mesh", Any), (@"meshes\mine\old.nif", Nif()));
        AddOn(m, "modx - Addon.esm", m.Root, p => Model(p, "SFA_Lamp", "add\\lamp.nif"));
        // the add-on also has the main mod's leftover, which names itself: the main mod replaces nothing of its add-on
        Archive(m.Root, "modx - Addon - Main.ba2", (@"meshes\add\lamp.nif", Nif()), (@"meshes\add\old.nif", Nif()), (@"meshes\mine\old.nif", MeshFilesTests.Nif([], @"meshes\mine\old.nif")));
        if (installed) Deploy(m);
        var main = m.Run(s => s with { Plugin = Path.Combine(dir, "modx.esm") });
        Assert.Equal((3, 0), (main.ModFiles, main.NotJudged.Count));
        Assert.Equal(@"meshes\mine\old.nif", Assert.Single(main.Unused).Path);
        Assert.Contains("modx - Main.ba2", main.Searched);
        Assert.DoesNotContain("modx - Addon - Main.ba2", main.Searched);
        var addon = m.Run(s => s with { Plugin = Path.Combine(dir, "modx - Addon.esm") });
        Assert.Equal((3, 1, 1), (addon.ModFiles, addon.UsedByName, addon.Replaces));
        Assert.Equal(@"meshes\add\old.nif", Assert.Single(addon.Unused).Path);
    }

    [Fact]
    public void Another_plugins_voice_and_face_files_are_known_by_its_lines_and_npcs()
    {
        using var m = new Mod();
        m.Loose(m.Root, @"sound\voice\addon.esm\any\00001234.wem");
        m.Loose(m.Root, @"sound\voice\addon.esm\any\00001235.wem");
        m.Loose(m.Root, @"sound\voice\modx.esm\any\00009999.wem");
        string face = "";
        AddOn(m, "addon.esm", m.Root, p =>
        {
            var npc = p.Npcs.AddNew("SFA_Npc");
            face = $@"meshes\actors\character\facegendata\facegeom\addon.esm\{npc.FormKey.ID:x8}.nif";
            var q = p.Quests.AddNew("SFA_Quest");
            var topic = new DialogTopic(p) { EditorID = "SFA_Topic", Quest = q.ToLink<IQuestGetter>() };
            q.DialogTopics.Add(topic);
            var info = new DialogResponses(p) { EditorID = "SFA_Info" };
            info.Responses.Add(new DialogResponse { ResponseText = "hello", WEMFile = 0x01001234 });
            topic.Responses.Add(info);
        });
        m.Loose(m.Root, face, Nif());
        var r = m.Run();
        Assert.Equal(new[] { face, @"sound\voice\addon.esm\any\00001234.wem" }, r.UsedByOthers.Select(u => u.Path).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { @"sound\voice\addon.esm\any\00001235.wem", @"sound\voice\modx.esm\any\00009999.wem" }, r.Unused.Select(u => u.Path).Order(StringComparer.Ordinal).ToArray());
        Assert.Empty(r.NotJudged);
    }

    [Fact]
    public void Nothing_is_called_unused_when_a_masters_records_couldnt_all_be_read()
    {
        using var m = new Mod(p => Model(p, "SFM_Hat", "mine\\hat.nif"));
        var dir = m.W.Sub("addon");
        m.Loose(dir, @"meshes\add\old.nif", Nif());
        var plugin = AddOn(m, "addon.esm", dir);
        // a field that says it is longer than its record
        var d = File.ReadAllBytes(m.Plugin);
        var at = d.AsSpan().IndexOf("EDID\u0009\0SFM_Misc"u8);
        Assert.True(at > 0);
        d[at + 4] = 0xFF; d[at + 5] = 0xFF;
        File.WriteAllBytes(m.Plugin, d);
        var r = m.Run(s => s with { Plugin = plugin, MastersDirs = [m.W.Dir, m.Root] });
        Assert.Empty(r.Unused);
        Assert.Contains("modx.esm's stored text couldn't all be read", Assert.Single(r.NotJudged).Why);
        Assert.Contains("modx.esm's stored text may not all have been read", Assert.Single(r.NotChecked));
    }

    [Fact]
    public void A_script_or_particle_file_of_another_plugin_can_name_a_mesh()
    {
        using var m = new Mod();
        m.Loose(m.Root, @"meshes\mine\a.nif", Nif());
        m.Loose(m.Root, @"meshes\mine\b.nif", Nif());
        m.Loose(m.Root, @"meshes\mine\c.nif", Nif());
        Deploy(m);
        AddOn(m, "addon.esm", m.Data, p => p.MiscItems.AddNew("SFA_Misc").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [new ScriptEntry { Name = "SFA:Loose" }] });
        m.Loose(m.Data, @"scripts\SFA\Loose.pex", Encoding.ASCII.GetBytes("\0\u000Emine\\a.nif\0"));
        Archive(m.Data, "addon - Main.ba2", (@"particles\x.psfx", Encoding.ASCII.GetBytes("\"meshes\\mine\\b.nif\"")));
        var r = m.Run();
        Assert.Equal(new[] { @"meshes\mine\a.nif", @"meshes\mine\b.nif" }, r.UsedByOthers.Select(u => u.Path).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(@"meshes\mine\c.nif", Assert.Single(r.Unused).Path);
    }

    [Fact]
    public void Other_plugins_arent_read_when_the_plugin_names_every_file_itself()
    {
        using var m = new Mod(p => Model(p, "SFM_Hat", "mine\\hat.nif"));
        m.Pack((@"meshes\mine\hat.nif", Nif()));
        File.WriteAllBytes(Path.Combine(m.Root, "bad.esm"), Any);
        var r = m.Run();
        Assert.Empty(r.Asked);
        Assert.Empty(r.NotChecked);
        Assert.Equal(0, r.ExitCode);
    }

    [Fact]
    public void A_file_the_build_lacks_and_an_installed_copy_has_loose_gets_a_note()
    {
        using var m = new Mod(p => { Model(p, "SFM_A", "mine\\a.nif"); Model(p, "SFM_B", "mine\\b.nif"); });
        m.Loose(m.Root, @"meshes\mine\a.nif", Nif());
        Deploy(m);
        m.Loose(m.Data, @"meshes\mine\b.nif", Nif());
        var note = Assert.Single(m.Run().Notes, n => n.Contains("installed copy"));
        Assert.StartsWith("1 named file is loose in", note);
        Assert.EndsWith(@"may be missing from this copy of the mod: meshes\mine\b.nif", note);
        // the plugin in Data itself, or the file in the mod too: no note
        Assert.DoesNotContain(m.Run(s => s with { Plugin = Path.Combine(m.Data, "modx.esm") }).Notes, n => n.Contains("installed copy"));
        m.Loose(m.Root, @"meshes\mine\b.nif", Nif());
        Assert.DoesNotContain(m.Run().Notes, n => n.Contains("installed copy"));
    }

    [Fact]
    public void A_masters_file_that_the_plugin_names_too_isnt_noted_as_missing_from_the_build()
    {
        using var m = new Mod(p => Model(p, "SFM_A", "mine\\a.nif"));
        m.Loose(m.Root, @"meshes\mine\a.nif", Nif());
        Deploy(m);
        var dir = m.W.Sub("addon");
        var plugin = AddOn(m, "addon.esm", dir, p => Model(p, "SFA_A", "mine\\a.nif"));
        CopyInto(dir, m.Data);
        Assert.DoesNotContain(m.Run(s => s with { Plugin = plugin }).Notes, n => n.Contains("installed copy"));
    }

    [Fact]
    public void Meshes_arent_called_unused_when_the_games_archives_werent_found()
    {
        using var m = new Mod(Voiced);
        m.Pack(Leftovers);
        File.Delete(Path.Combine(m.Data, "Starfield - Meshes.ba2"));
        OnlyTheVoiceFileIsUnused(m.Run(), "the game's archives weren't found");
    }

    [Fact]
    public void Nothing_is_called_unused_when_a_dialogue_line_couldnt_be_read()
    {
        using var m = new Mod(Voiced);
        m.Pack(Leftovers);
        var d = File.ReadAllBytes(m.Plugin);
        var at = Enumerable.Range(24, d.Length - 48).Single(i => d.AsSpan(i, 4).SequenceEqual("INFO"u8) && d.AsSpan(i + 24, 4).SequenceEqual("EDID"u8));
        d[at + 10] |= 0x04;   // says that it is compressed, which it isn't
        File.WriteAllBytes(m.Plugin, d);
        var r = m.Run();
        Assert.Empty(r.Unused);
        Assert.Equal(3, r.NotJudged.Count);
        Assert.Contains("dialogue lines couldn't all be read", Assert.Single(r.NotJudged, u => u.Kind == "voice").Why);
        Assert.All(r.NotJudged.Where(u => u.Kind != "voice"), u => Assert.Contains("stored text couldn't all be read", u.Why));
    }

    [Fact]
    public void Meshes_arent_called_unused_when_a_record_couldnt_be_read()
    {
        using var m = new Mod(p =>
        {
            Voiced(p);
            p.MiscItems.AddNew("SFM_Text").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = { new ScriptEntry { Name = "SfmTest:Spawner", Properties = { new ScriptStringProperty { Name = "Path", Data = "x" } } } } };
        });
        m.Pack(Leftovers);
        var d = File.ReadAllBytes(m.Plugin);
        d[d.AsSpan().IndexOf("\u0004\0Path"u8) + 6] = 0xEE;   // a property type that no reader knows
        File.WriteAllBytes(m.Plugin, d);
        OnlyTheVoiceFileIsUnused(m.Run(), "the plugin's records couldn't all be read");
    }

    static string[] Paths(IEnumerable<UnusedAsset> l) => l.Select(u => u.Path).Order(StringComparer.Ordinal).ToArray();

    [Theory]
    [InlineData("facebones")]
    [InlineData("game mesh")]
    [InlineData("face")]
    public void New_geometry_for_an_installed_main_mods_mesh_that_no_record_names_is_used(string which)
    {
        uint npc = 0;
        using var m = new Mod(p => { Model(p, "SFM_Hat", "mine\\hat.nif"); npc = p.Npcs.AddNew("SFM_Face").FormKey.ID; });
        m.Loose(m.Root, @"meshes\mine\hat.nif", Nif());
        var mesh = which switch
        {
            "facebones" => @"meshes\mine\hat_facebones.nif",
            "game mesh" => @"meshes\game\a.nif",
            _ => $@"meshes\actors\character\facegendata\facegeom\modx.esm\{npc:x8}.nif",
        };
        m.Loose(m.Root, mesh, Nif(@"ab\new"));
        m.Loose(m.Root, @"meshes\mine\old.nif", Nif(@"ab\old"));
        var dir = m.W.Sub("addon");
        m.Loose(dir, @"geometries\ab\new.mesh");
        m.Loose(dir, @"geometries\ab\old.mesh");
        m.Loose(dir, @"geometries\ab\nobody.mesh");
        var plugin = AddOn(m, "addon.esm", dir);
        // before the add-on is installed, with the main mod's own folder, and with both installed
        var alone = m.Run(s => s with { Plugin = plugin, MastersDirs = [m.W.Dir, m.Root] });
        Deploy(m);
        CopyInto(dir, m.Data);
        var both = m.Run(s => s with { Plugin = plugin });
        foreach (var r in new[] { alone, both }) Assert.Equal(@"geometries\ab\new.mesh", Assert.Single(r.UsedByOthers).Path);
        Assert.Equal(new[] { @"geometries\ab\nobody.mesh", @"geometries\ab\old.mesh" }, Paths(alone.Unused));
        // in Data nobody knows whose the mesh is that names old.mesh
        Assert.Equal(@"geometries\ab\nobody.mesh", Assert.Single(both.Unused).Path);
        Assert.Contains(@"old.nif names it, and it isn't known whose that mesh is", Assert.Single(both.NotJudged).Why);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Geometry_of_the_main_mod_that_an_add_ons_replacement_of_a_game_mesh_names_is_used(bool installed)
    {
        using var m = new Mod();
        m.Pack((@"geometries\ab\panel.mesh", Any), (@"geometries\ab\old.mesh", Any));
        AddOn(m, "addon.esm", m.Root);
        Archive(m.Root, "addon - Main.ba2", (@"meshes\game\a.nif", Nif(@"ab\panel")));
        if (installed) Deploy(m);
        var r = m.Run(s => installed ? s with { Plugin = Path.Combine(m.Data, "modx.esm") } : s);
        Assert.Equal(@"addon.esm uses meshes\game\a.nif, which names it", Assert.Single(r.UsedByOthers).Why);
        Assert.Equal(@"geometries\ab\old.mesh", Assert.Single(r.Unused).Path);
    }

    [Fact]
    public void A_particle_file_that_an_add_ons_record_names_is_the_add_ons()
    {
        using var m = new Mod();
        m.Loose(m.Root, @"meshes\mine\a.nif", Nif());
        Deploy(m);
        AddOn(m, "addon.esm", m.Data, p => p.MiscItems.AddNew("SFA_Text").VirtualMachineAdapter = new VirtualMachineAdapter
            { Scripts = { new ScriptEntry { Name = "SfmTest:Spawner", Properties = { new ScriptStringProperty { Name = "Path", Data = "Particles\\add\\x.psfx" } } } } });
        m.Loose(m.Data, @"particles\add\x.psfx", Encoding.ASCII.GetBytes("\"meshes\\mine\\a.nif\""));
        Assert.Equal("addon.esm uses it", Assert.Single(m.Run().UsedByOthers).Why);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_missing_mesh_of_an_add_on_leaves_geometry_open_unless_only_a_game_records_override_names_it(bool overrides)
    {
        using var m = new Mod();
        m.Loose(m.Root, @"geometries\ab\old.mesh");
        Deploy(m);
        m.Plugin = Path.Combine(m.Data, "modx.esm");
        m.Loose(m.Data, @"geometries\ab\old.mesh");
        uint misc = 0;
        File.Move(m.W.Build("game", p => misc = p.MiscItems.First().FormKey.ID), Path.Combine(m.W.Dir, "sfbgs003.esm"));
        File.Copy(Path.Combine(m.W.Dir, "sfbgs003.esm"), Path.Combine(m.Data, "sfbgs003.esm"));
        AddOn(m, "addon.esm", m.Data, p =>
        {
            var x = overrides ? new MiscItem(new FormKey("sfbgs003.esm", misc), StarfieldRelease.Starfield) { EditorID = "SFM_Misc" } : p.MiscItems.AddNew("SFA_Misc");
            x.Model = new Model { File = new AssetLink<StarfieldModelAssetType>("gone\\lamp.nif") };
            if (overrides) p.MiscItems.Add(x);
        }, overrides ? ["sfbgs003.esm"] : []);
        var r = m.Run(s => s with { ModFolders = [m.Root] });
        Assert.Contains("addon.esm", r.Asked);
        if (overrides) Assert.Equal(@"geometries\ab\old.mesh", Assert.Single(r.Unused).Path);
        else Assert.Contains(@"addon.esm names meshes that weren't found (meshes\gone\lamp.nif)", Assert.Single(r.NotJudged).Why);
    }

    [Theory]
    [InlineData("SF_Chair [FURN:0009AB:Starfield.esm]", true)]
    [InlineData("SF_Chair [FURN:0009AB:MyMod.esm]", false)]
    public void Whose_record_a_user_line_names(string user, bool official) => Assert.Equal(official, AssetUse.IsOfficialsRecord(user));

    /// <summary>Everything that makes a file count as used, on one add-on. The files are taken from its own run, so every rule of the
    /// first answer is compared with the answer it gives as another plugin. A new rule fails here until it has a file.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Another_plugin_uses_every_file_that_its_own_run_calls_used(bool installed)
    {
        using var m = new Mod(null, @"meshes\ship\hull.nif");
        (uint only, uint mine) = (0, 0);
        FormKey key = default;
        // a master that only the add-on has
        File.Move(m.W.Build("only", p => { Voiced(p); only = p.Npcs.First(n => n.EditorID == "SFM_Speaker").FormKey.ID; key = p.Keywords.First().FormKey; }), Path.Combine(m.W.Dir, "only.esm"));
        var dir = m.W.Sub("addon");
        AddOn(m, "addon.esm", dir, p =>
        {
            Model(p, "SFA_Hat", "add\\hat.nif");
            mine = p.Npcs.AddNew("SFA_Npc").FormKey.ID;
            var q = p.Quests.AddNew("SFA_Quest");
            var topic = new DialogTopic(p) { EditorID = "SFA_Topic", Quest = q.ToLink<IQuestGetter>() };
            q.DialogTopics.Add(topic);
            var info = new DialogResponses(p) { EditorID = "SFA_Info" };
            info.Responses.Add(new DialogResponse { ResponseText = "hello", WEMFile = 0x01001234 });
            topic.Responses.Add(info);
            p.FormLists.First().Items.Add(new FormLink<IStarfieldMajorRecordGetter>(new FormKey("only.esm", key.ID)));
        }, "only.esm");
        File.Move(Path.Combine(m.W.Dir, "only.esm"), Path.Combine(m.Data, "only.esm"));
        const string faces = @"meshes\actors\character\facegendata\facegeom\";
        var files = new (string Rel, byte[] Data)[]
        {
            (@"meshes\add\hat.nif", Nif(@"ab\hat")), (@"geometries\ab\hat.mesh", Any), (@"meshes\add\hat_facebones.nif", Nif()), (@"meshes\add\thrown.nif", Nif()),
            (@"meshes\ship\hull.nif", Nif()), (@"meshes\lod\add\far.nif", Nif()), (faces + $@"addon.esm\{mine:x8}.nif", Nif()), (faces + $@"only.esm\{only:x8}.nif", Nif()),
            (@"sound\voice\addon.esm\any\00001234.wem", Any), (@"sound\voice\only.esm\sfmvoice\0000abcd.wem", Any),
        };
        Archive(dir, "addon - Main.ba2", (@"particles\add\x.psfx", Encoding.ASCII.GetBytes("\"meshes\\add\\thrown.nif\"")));
        foreach (var (rel, data) in files) m.Loose(dir, rel, data);
        var own = m.Run(s => s with { Plugin = Path.Combine(dir, "addon.esm"), MastersDirs = [m.W.Dir, m.Root] });
        Assert.Empty(own.Unused.Concat(own.NotJudged).Concat(own.UsedByOthers));
        Assert.Equal(Enum.GetValues<AssetRule>(), own.Used.Select(u => u.Rule).Distinct().Order());

        // the main mod ships them instead, and is asked about
        foreach (var top in new[] { "meshes", "geometries", "sound" }) Directory.Delete(Path.Combine(dir, top), true);
        foreach (var u in own.Used) m.Loose(m.Root, u.Path, files.Single(f => f.Rel == u.Path).Data);
        if (installed) CopyInto(dir, m.Data);
        var r = m.Run(s => s with { MastersDirs = installed ? [m.W.Dir] : [m.W.Dir, dir] });
        Assert.Empty(r.Unused.Concat(r.NotJudged));
        // these two don't depend on a plugin, so the main mod uses them itself
        var its = own.Used.Where(u => u.Rule is not (AssetRule.Lod or AssetRule.Replaces)).ToList();
        Assert.Equal(its.Select(u => (u.Path, u.Rule, "addon.esm")).Order(), r.Used.Where(u => u.By != "modx.esm").Select(u => (u.Path, u.Rule, u.By)).Order());
        Assert.Equal(its.Count, r.UsedByOthers.Count);
    }

    [Fact]
    public void Two_plugins_with_one_name_before_the_extension_both_have_the_archives()
    {
        using var m = new Mod(p => Model(p, "SFM_Hat", "mine\\hat.nif"));
        m.Pack((@"meshes\mine\hat.nif", Nif()), (@"meshes\mine\lamp.nif", Nif()), (@"meshes\mine\old.nif", Nif()));
        var esp = Path.Combine(m.Root, "modx.esp");
        var p = Plugin.New("modx.esp", PluginStyle.Full, "test", "made-up twin");
        Model(p, "SFM_Lamp", "mine\\lamp.nif");
        using (var g = new GameData(m.W.Dir)) PluginWriter.Write(p, m.Root, g, new WriteOptions { GapCheck = false, FixEffects = false });
        foreach (var (plugin, its) in new[] { (esp, "modx.esm uses it"), (m.Plugin, "modx.esp uses it") })
        {
            var r = m.Run(s => s with { Plugin = plugin });
            Assert.Equal((3, 1, 1), (r.ModFiles, r.UsedByName, r.ExitCode));
            Assert.Equal(its, Assert.Single(r.UsedByOthers).Why);
            Assert.Equal(@"meshes\mine\old.nif", Assert.Single(r.Unused).Path);
            Assert.Contains(r.Notes, n => n.Contains("has the same name before the extension"));
        }
        // in Data too, where neither is the other's master
        Deploy(m);
        Assert.Equal("modx.esm uses it", Assert.Single(m.Run(s => s with { Plugin = Path.Combine(m.Data, "modx.esp") }).UsedByOthers).Why);
    }

    [Fact]
    public void A_file_that_replaces_one_in_an_archive_an_ini_lists_is_used_whoever_has_the_archive()
    {
        using var m = new Mod();
        m.Pack((@"meshes\other\gun.nif", Nif()));
        File.Move(m.W.Build("stranger"), Path.Combine(m.Data, "stranger.esm"));
        Archive(m.Data, "stranger - Main.ba2", (@"meshes\other\gun.nif", Nif()));
        var ini = Path.Combine(m.W.Dir, "my.ini");
        File.WriteAllText(ini, "[Archive]\nsResourceArchiveList=stranger - Main.ba2\n");
        Assert.Single(m.Run().Unused);
        Assert.Equal((0, 1, 0), (m.Run(s => s with { Inis = [ini] }).Unused.Count, m.Run(s => s with { Inis = [ini] }).Replaces, m.Run(s => s with { Inis = [ini] }).ExitCode));
    }

    [Fact]
    public void An_older_installed_copy_of_the_mods_mesh_doesnt_make_a_leftover_used()
    {
        using var m = new Mod();
        m.Loose(m.Root, @"meshes\mine\pole.nif", Nif(@"ab\new"));
        m.Loose(m.Root, @"geometries\ab\new.mesh");
        m.Loose(m.Root, @"geometries\ab\old.mesh");
        Deploy(m);
        m.Loose(m.Data, @"meshes\mine\pole.nif", Nif(@"ab\old"));
        AddOn(m, "addon.esm", m.Data, p => Model(p, "SFA_Pole", "mine\\pole.nif"));
        var r = m.Run();
        Assert.Equal(new[] { @"geometries\ab\new.mesh", @"meshes\mine\pole.nif" }, Paths(r.UsedByOthers));
        Assert.Equal(@"geometries\ab\old.mesh", Assert.Single(r.NotJudged).Path);
        Assert.Contains("is an older one of this mod's or another mod's", r.NotJudged[0].Why);
        Assert.Equal(1, r.ExitCode);
    }

    [Fact]
    public void A_loose_file_that_names_a_mesh_in_a_shared_folder_is_the_add_ons_or_its_owner_isnt_known()
    {
        using var m = new Mod();
        foreach (var n in new[] { "a", "b", "c", "d" }) m.Loose(m.Root, $@"meshes\mine\{n}.nif", Nif());
        Deploy(m);
        AddOn(m, "addon.esm", m.Data, p => p.MiscItems.AddNew("SFA_Misc").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [new ScriptEntry { Name = "Pole" }] });
        m.Loose(m.Data, @"scripts\Pole.pex", Encoding.ASCII.GetBytes("\0\u000Emine\\a.nif\0"));
        m.Loose(m.Data, @"particles\addon.esm\output.blob", Encoding.ASCII.GetBytes("\0data/meshes/mine/b.nif\0"));
        m.Loose(m.Data, @"materials\addon\x.json", Encoding.ASCII.GetBytes("\"meshes\\\\mine\\\\c.nif\""));
        var r = m.Run();
        Assert.Equal(@"meshes\mine\a.nif", Assert.Single(r.UsedByOthers).Path);
        Assert.Equal(new[] { @"meshes\mine\b.nif", @"meshes\mine\c.nif" }, Paths(r.NotJudged));
        Assert.All(r.NotJudged, u => Assert.Contains("it isn't known whose file that is", u.Why));
        Assert.Equal(@"meshes\mine\d.nif", Assert.Single(r.Unused).Path);
    }

    [Fact]
    public void What_another_plugins_own_doubts_leave_open_isnt_judged_and_the_rest_is()
    {
        using var m = new Mod();
        m.Pack((@"meshes\mine\old.nif", Nif()), (@"geometries\ab\open.mesh", Any), (@"geometries\ab\old.mesh", Any));
        AddOn(m, "addon.esm", m.Root);
        // the add-on's mesh in a face folder of a plugin that nobody has
        (string, byte[]) open = (@"meshes\actors\character\facegendata\facegeom\stranger.esm\00000800.nif", Nif(@"ab\open"));
        Archive(m.Root, "addon - Main.ba2", open);
        var r = m.Run();
        Assert.Equal(@"geometries\ab\open.mesh", Assert.Single(r.NotJudged).Path);
        Assert.Equal(new[] { @"geometries\ab\old.mesh", @"meshes\mine\old.nif" }, Paths(r.Unused));
        // a mesh whose geometry names can't be read leaves only geometry open
        Archive(m.Root, "addon - Main.ba2", open, (@"meshes\add\bad.nif", Any));
        r = m.Run();
        Assert.Equal(@"meshes\mine\old.nif", Assert.Single(r.Unused).Path);
        Assert.Contains(r.NotJudged, u => u.Path == @"geometries\ab\old.mesh" && u.Why.Contains(@"meshes\add\bad.nif of addon.esm couldn't be read"));
        Assert.Contains(@"meshes\add\bad.nif of addon.esm", Assert.Single(r.NotChecked));
    }

    [Theory]
    [InlineData("damaged", "addon.esm couldn't be read")]
    [InlineData("no master", "its master gone.esm wasn't found")]
    [InlineData("only its archive", "no plugin named \"modx - Addon\" was found for modx - Addon - Main.ba2")]
    public void Nothing_is_called_unused_when_an_add_on_that_should_be_asked_cant_be(string problem, string why)
    {
        using var m = new Mod(Voiced);
        m.Pack(Leftovers);
        Deploy(m);
        m.Plugin = Path.Combine(m.Data, "modx.esm");
        Assert.Equal(3, m.Run().Unused.Count);
        if (problem == "damaged") File.WriteAllBytes(Path.Combine(m.Data, "addon.esm"), Any);
        if (problem == "only its archive") Archive(m.Data, "modx - Addon - Main.ba2", (@"textures\x.txt", Any));
        if (problem == "no master")
        {
            var gone = Path.Combine(m.W.Dir, "gone.esm");
            FormKey key = default;
            File.Move(m.W.Build("gone", p => key = p.Keywords.First().FormKey), gone);
            AddOn(m, "addon.esm", m.Data, p => p.FormLists.First().Items.Add(new FormLink<IStarfieldMajorRecordGetter>(new FormKey("gone.esm", key.ID))), "gone.esm");
            File.Delete(gone);
        }
        var r = m.Run();
        Assert.Empty(r.Unused);
        Assert.Equal(3, r.NotJudged.Count);
        Assert.Contains(r.NotJudged, u => u.Why.Contains(why));
        Assert.Equal(1, r.ExitCode);
        if (problem == "only its archive") Assert.Contains(r.Notes, n => n.StartsWith("modx - Addon - Main.ba2 is looked at as this mod's"));
        else Assert.Contains("addon.esm couldn't be read", Assert.Single(r.NotChecked));
    }

    [Fact]
    public void Text_scan_reads_paths_out_of_bytes()
    {
        var m = new AssetUse.Mentions();
        m.Scan(Encoding.ASCII.GetBytes("\u0001\u0002Data\\Meshes\\A\\B.nif\0junk.nifx\0C.mesh\0"), "t");
        Assert.True(m.Names(@"meshes\a\b.nif", "x"));
        Assert.True(m.Names(@"geometries\zz\c.mesh", "x"));
        Assert.False(m.Names(@"meshes\junk.nif", "x"));
    }
}
