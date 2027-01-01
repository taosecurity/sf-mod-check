// find shows the values inside packed data by name (0.42.0): --full, --fields, --where and --versions.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

/// <summary>A made-up load order: Base.esm with records that hold packed data, and Mod.esm, which changes some of it.</summary>
public sealed class PackedGame : Sandbox
{
    public static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    public readonly string Data;
    public readonly FormKey Keyword, Swap, Empty, Atmo, Parent, Everything, Large, Inside, Child, Middle, Lost, More, Loop, Counted;

    public PackedGame()
    {
        Data = Sub("Data");
        var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
        Keyword = b.Keywords.AddNew("P_Keyword").FormKey;
        var parent = b.Atmospheres.AddNew("P_Parent");
        Parent = parent.FormKey;
        parent.REFL = PackedBlock.Whole(1, 12, "Thick", Keyword.ID);
        Atmosphere Under(string id, Atmosphere on, float height)
        {
            var a = b.Atmospheres.AddNew(id);
            a.ReflectionParent.SetTo(on);
            a.ReflectionDiff = PackedBlock.Difference(on.FormKey.ID, height, "Thin");
            return a;
        }
        var middle = Under("P_Middle", parent, 2);
        (Middle, Child) = (middle.FormKey, Under("P_Child", middle, 3).FormKey);
        var lost = Under("P_Lost", middle, 4);
        lost.ReflectionParent.SetTo(FormKey.Factory("000FFF:Base.esm"));
        Lost = lost.FormKey;
        var parts = Under("P_Parts", parent, 6).FormKey;
        var (one, two) = (Under("P_Loop", parent, 1), Under("P_LoopToo", parent, 1));
        one.ReflectionParent.SetTo(two);
        two.ReflectionParent.SetTo(one);
        Loop = one.FormKey;
        LayeredMaterialSwap New(string id, byte[] block)
        {
            var s = b.LayeredMaterialSwaps.AddNew(id);
            s.REFL = block;
            return s;
        }
        Swap = New("P_Swap", PackedBlock.Swap([Keyword.ID], ("a.mat", 0, "b.mat"), ("c.mat", Keyword.ID, "d.mat"))).FormKey;
        Empty = New("P_Empty", PackedBlock.Swap([])).FormKey;
        Everything = New("P_Everything", PackedBlock.Everything()).FormKey;
        Large = New("P_Large", PackedBlock.Swap([], ("placeholder", 0, "for a large block"))).FormKey;
        var broken = New("P_Broken", [.. "BETH"u8, 1, 2, 3]).FormKey;
        New("P_Unread", [.. "BETH"u8, 1, 2, 3]);
        var renamed = b.Keywords.AddNew("P_OldName").FormKey;
        New("P_Plain", PackedBlock.PlainLink(renamed.ID));
        var squeezed = New("P_Squeezed", PackedBlock.Swap([], ("placeholder", 0, "for a large block"))).FormKey;
        var (added, gone) = (b.LayeredMaterialSwaps.AddNew("P_Added").FormKey, New("P_Gone", PackedBlock.Swap([Keyword.ID])).FormKey);
        var same = New("P_Same", PackedBlock.Swap([Keyword.ID])).FormKey;
        var more = b.VolumetricLightings.AddNew("P_More");
        more.REFL = PackedBlock.Everything(7);
        More = more.FormKey;
        var loud = new PackedBlock();
        b.VolumetricLightings.AddNew("P_Loud").REFL = loud.Class("Test::Loudness", 0, ("ByName", PackedBlock.Map, 32)).Class("Test::Level", 0, ("Mode", PackedBlock.Text, 1))
            .Chunk("OBJT", loud.Name("Test::Loudness")).Chunk("MAPC", PackedBlock.Text, loud.Name("Test::Level"), 1u, "one", "Loud").Done();
        var atmo = b.Atmospheres.AddNew("P_Atmo");
        atmo.ReflectionDiff = PackedBlock.Difference(Parent.ID, 95000, "Thin");
        Atmo = atmo.FormKey;
        var inside = b.MiscItems.AddNew("P_Inside");
        inside.Components.Add(new HoudiniDataComponent { PCCC = PackedBlock.Swap([], ("in.mat", 0, "side.mat")) });
        Inside = inside.FormKey;
        var twice = b.MiscItems.AddNew("P_Twice");
        for (int i = 0; i < 2; i++) twice.Components.Add(new HoudiniDataComponent { PCCC = PackedBlock.Swap([], ("in.mat", 0, "side.mat"), ("too.mat", 0, "side.mat")) });
        var list = b.FormLists.AddNew("P_Long");   // a large record without a block
        for (int i = 0; i < 8000; i++) list.Items.Add(b.Keywords.First().ToLink());
        var counted = b.Atmospheres.AddNew("P_CountedParent");
        counted.REFL = PackedBlock.Counted(1, Keyword.ID);
        var counts = Under("P_Counted", counted, 0);
        counts.ReflectionDiff = PackedBlock.Counted();
        Counted = counts.FormKey;
        using (var g = new GameData(Data)) PluginWriter.Write(b, Data, g, NoGap);
        SetLarge(Path.Combine(Data, "Base.esm"), Large.ID, LargeSwap("new1999.mat"));
        SetLarge(Path.Combine(Data, "Base.esm"), squeezed.ID, LargeSwap("squeezed.mat"), compress: true);

        using (var g = new GameData(Data))
        {
            var cache = g.Open("Base.esm").ToImmutableLinkCache();
            var m = Plugin.New("Mod.esm", PluginStyle.Light, "test", "made-up mod");
            LayeredMaterialSwap Copy(FormKey key) => (LayeredMaterialSwap)cache.ResolveAllContexts<ILayeredMaterialSwap, ILayeredMaterialSwapGetter>(key).First().GetOrAddAsOverride(m);
            Copy(Swap).REFL = PackedBlock.Swap([Keyword.ID], ("a.mat", 0, "changed.mat"), ("c.mat", 0, "d.mat"));
            Copy(broken).REFL = PackedBlock.Swap([]);
            m.Keywords.AddNew("P_ModKeyword");
            m.LayeredMaterialSwaps.AddNew("P_New").REFL = PackedBlock.Swap([], ("n.mat", 0, "new0.mat"));
            ((Keyword)cache.ResolveAllContexts<IKeyword, IKeywordGetter>(renamed).First().GetOrAddAsOverride(m)).EditorID = "P_NewName";
            Copy(added).REFL = PackedBlock.Swap([0x01000000 | m.Keywords.Single(k => k.EditorID == "P_ModKeyword").FormKey.ID]);
            Copy(gone).REFL = null;
            byte[] Unused(params object[] keywords)   // a swap without entries, with a name that nothing uses
            {
                var named = new PackedBlock();
                named.Class("Test::Swap", 0, ("Keywords", PackedBlock.List, 16), ("Entries", PackedBlock.List, 16), ("SwapsCollection", PackedBlock.List, 16)).Name("unused");
                return named.Chunk("OBJT", named.Name("Test::Swap")).Chunk("LIST", keywords).Chunk("LIST", PackedBlock.None, 0u).Chunk("LIST", PackedBlock.None, 0u).Done();
            }
            Copy(Empty).REFL = Unused(PackedBlock.None, 0u);
            Copy(same).REFL = Unused(PackedBlock.Ref, 1u, PackedBlock.UInt32, Keyword.ID);
            Copy(Large).REFL = PackedBlock.Swap([]);
            var a = (Atmosphere)cache.ResolveAllContexts<IAtmosphere, IAtmosphereGetter>(Atmo).First().GetOrAddAsOverride(m);
            a.ReflectionDiff = PackedBlock.Difference(Parent.ID, 5, "Thin");
            foreach (var key in new[] { Child, Lost }) cache.ResolveAllContexts<IAtmosphere, IAtmosphereGetter>(key).First().GetOrAddAsOverride(m);
            var mid = (Atmosphere)cache.ResolveAllContexts<IAtmosphere, IAtmosphereGetter>(Middle).First().GetOrAddAsOverride(m);
            mid.ReflectionDiff = PackedBlock.Difference(Parent.ID, 22, "Thin");
            var other = (Atmosphere)cache.ResolveAllContexts<IAtmosphere, IAtmosphereGetter>(parts).First().GetOrAddAsOverride(m);
            other.ReflectionDiff = PackedBlock.Difference(Parent.ID, 7, "Thin", 2);
            var i = (MiscItem)cache.ResolveAllContexts<IMiscItem, IMiscItemGetter>(Inside).First().GetOrAddAsOverride(m);
            i.Components.OfType<HoudiniDataComponent>().Single().PCCC = PackedBlock.Swap([], ("in.mat", 0, "outside.mat"));
            PluginWriter.Write(m, Data, g, NoGap);
        }
        using (var g = new GameData(Data))
        {
            // for PackedSourcesTests: two masters have P_Middle, and this plugin only has its child
            var cache = new[] { g.Open("Base.esm"), g.Open("Mod.esm") }.ToImmutableLinkCache();
            var late = Plugin.New("Late.esm", PluginStyle.Full, "test", "made-up later mod");
            cache.ResolveAllContexts<IAtmosphere, IAtmosphereGetter>(Child).First().GetOrAddAsOverride(late);
            late.FormLists.AddNew("P_List").Items.Add(cache.Resolve<IKeywordGetter>("P_ModKeyword").ToLink());
            PluginWriter.Write(late, Data, g, NoGap);
        }
        SetLarge(Path.Combine(Data, "Mod.esm"), Large.ID, LargeSwap("changed.mat"));
        File.WriteAllLines(Path.Combine(Dir, "Plugins.txt"), ["*Base.esm", "*Mod.esm"]);
    }

    /// <summary>A swap of over 65,535 bytes; last: the last entry's new material.</summary>
    public static byte[] LargeSwap(string last) =>
        PackedBlock.Swap([], [.. Enumerable.Range(0, 2000).Select(i => ($"long\\path\\to\\material{i}.mat", 0u, i == 1999 ? last : $"new{i}.mat"))]);

    /// <summary>Gives a record's REFL a block that Mutagen can't write: over 65,535 bytes, with its size in an XXXX in front.</summary>
    public static void SetLarge(string path, uint stored, byte[] block, bool compress = false)
    {
        var b = File.ReadAllBytes(path);
        var rec = Bytes.Items(b).Single(i => !i.Group && Bytes.U32(b, i.Off + 12) == stored);
        int start = (int)rec.Off + 24, end = start + (int)Bytes.U32(b, rec.Off + 4), at = start;
        while (System.Text.Encoding.ASCII.GetString(b, at, 4) != "REFL") at += 6 + Bytes.U16(b, at + 4);
        byte[] body = [.. b[start..at], .. "XXXX"u8, 4, 0, .. BitConverter.GetBytes(block.Length), .. "REFL"u8, 0, 0, .. block, .. b[(at + 6 + Bytes.U16(b, at + 4))..end]];
        if (compress)
        {
            var small = new MemoryStream();
            using (var z = new System.IO.Compression.ZLibStream(small, System.IO.Compression.CompressionLevel.Optimal, true)) z.Write(body);
            body = [.. BitConverter.GetBytes(body.Length), .. small.ToArray()];
            Assert.InRange(body.Length, 1, ushort.MaxValue);
        }
        byte[] after = [.. b[..start], .. body, .. b[end..]];
        if (compress) Bytes.SetU32(after, rec.Off + 8, Bytes.U32(after, rec.Off + 8) | 0x40000);
        foreach (var size in rec.Parents.Append(rec.Off)) Bytes.SetU32(after, size + 4, (uint)(Bytes.U32(after, size + 4) + after.Length - b.Length));
        File.WriteAllBytes(path, after);
    }

    public (int Code, string Out, string Err) Find(params string[] args)
    {
        var (code, stdout, stderr) = ExeTests.RunSplit(["find", .. args, "--data", Data, "--plugins", Path.Combine(Dir, "Plugins.txt"), "--quiet"]);
        return (code, stdout.ReplaceLineEndings("\n"), stderr.ReplaceLineEndings("\n"));
    }
}

public class PackedFindTests(PackedGame game) : IClassFixture<PackedGame>
{
    /// <summary>The lines of the tree under a top-level field, as they are printed.</summary>
    string Tree(string record, string field)
    {
        var (code, o, err) = game.Find(record, "--full");
        Assert.True(code == 0, o + err);
        var lines = o.Split('\n').SkipWhile(l => l != $"    {field}:").ToList();
        return string.Join("\n", lines.Take(1).Concat(lines.Skip(1).TakeWhile(l => l.StartsWith("     ", StringComparison.Ordinal))));
    }

    [Fact]
    public void Full_prints_the_values_by_name_and_the_links_by_EditorID()
    {
        Assert.Equal("""
                REFL:
                  Keywords: (1 entry)
                    [0]: P_Keyword [000800:Base.esm]
                  Entries: (2 entries)
                    [0]:
                      Key: "a.mat"
                      KeyMaterialPathForm: (empty)
                      OverrideMaterialPath: "changed.mat"
                      Properties:
                        Entries: (empty)
                    [1]:
                      Key: "c.mat"
                      KeyMaterialPathForm: (empty)
                      OverrideMaterialPath: "d.mat"
                      Properties:
                        Entries: (empty)
                  SwapsCollection: (empty)
            """.ReplaceLineEndings("\n"), Tree("P_Swap", "REFL"));
        Assert.Equal("""
                ReflectionDiff:
                  Settings:
                    pParent: P_Parent [000801:Base.esm]
                    Height: 5
                    Misc:
                      Type: "Thin"
                      Resources: (empty)
            """.ReplaceLineEndings("\n"), Tree("P_Atmo", "ReflectionDiff"));
        Assert.Contains("          Entries: (1 entry)\n            [0]:\n              Key: \"in.mat\"\n", game.Find("P_Inside", "--full").Out);
        // the name that the last loaded copy of the linked record has
        Assert.Matches("^    REFL:\n      RefID: P_NewName \\[[0-9A-F]{6}:Base.esm\\]\n      Count: 7$", Tree("P_Plain", "REFL"));
    }

    [Fact]
    public void Each_linked_record_is_found_by_its_number()
    {
        using var data = new GameData(game.Data);
        var plugins = new[] { "Base.esm", "Mod.esm" }.Select((n, i) => new PluginInfo(i, n, false, i == 0 ? [] : ["Base.esm"], (IStarfieldModDisposableGetter)data.Open(n)) { Path = Path.Combine(game.Data, n) }).ToList();
        var names = new PackedNames(plugins);
        var all = plugins.SelectMany(p => p.Mod.EnumerateMajorRecords()).GroupBy(r => r.FormKey).ToDictionary(g => g.Key, g => g.Last().EditorID);
        Assert.InRange(all.Count, 20, 100);
        Assert.All(all, r => Assert.Equal(r.Value, names.Name(r.Key)));
        Assert.Null(names.Name(FormKey.Factory("000FFF:Base.esm")));
    }

    [Fact]
    public void Full_prints_each_kind_of_value() => Assert.Equal("""
                REFL:
                  Small: -5
                  Byte: 200
                  Short: -300
                  Word: 60000
                  Int: -70000
                  Count: 4000000000
                  Long: -5000000000
                  Huge: 18000000000000000000
                  Yes: True
                  Float: 0.1
                  Double: 0.2
                  Title: "A "title"\nin two lines"
                  Mode: "Fast"
                  Shape:
                    Edge: "Clamp"
                    Controls: (2 entries)
                      [0]:
                        x: 1
                        y: 2
                      [1]:
                        x: 3
                        y: 4
                  Points: (2 entries)
                    [0]:
                      Class: "Test::Point"
                      x: 1.5
                      y: 2.5
                    [1]:
                      Class: "Test::Curve"
                      Edge: "Wrap"
                      Controls: (empty)
                  ByName: (2 entries)
                    [0]:
                      Key: "one"
                      Value:
                        x: 1
                        y: 1
                    [1]:
                      Key: "two"
                      Value:
                        x: 2
                        y: 2
                  Any:
                    Class: "Test::Point"
                    x: 5
                    y: 6
                  Nothing: (empty)
                  Owner: P_Parent [000801:Base.esm]
                  Sound:
                    Start:
                      High: 1
                      Low: 2
                    Stop:
                      High: 3
                      Low: 4
                    pForm: (empty)
                  More: (empty)
            """.ReplaceLineEndings("\n"), Tree("P_Everything", "REFL"));

    [Fact]
    public void Full_reads_a_block_of_over_65535_bytes_and_leaves_one_it_cant_read_as_bytes()
    {
        var (_, o, _) = game.Find("P_Large", "--full", "--max", "0");
        Assert.Contains("      Entries: (2000 entries)\n", o);
        Assert.Contains("        [1999]:\n          Key: \"long\\path\\to\\material1999.mat\"\n          KeyMaterialPathForm: (empty)\n          OverrideMaterialPath: \"changed.mat\"\n", o);
        Assert.Contains("          OverrideMaterialPath: \"squeezed.mat\"\n", game.Find("P_Squeezed", "--full", "--max", "0").Out);   // in a compressed record that is small itself
        Assert.Contains("    REFL: (7 bytes) 42 45 54 48 01 02 03\n", game.Find("P_Unread", "--full").Out);
    }

    [Fact]
    public void Json_has_the_values_as_objects()
    {
        using var j = JsonDocument.Parse(game.Find("P_Atmo", "--full", "--json").Out);
        var tree = j.RootElement.GetProperty("matches")[0].GetProperty("tree");
        Assert.Equal("5", tree.GetProperty("ReflectionDiff").GetProperty("Settings").GetProperty("Height").ToString());
    }

    [Fact]
    public void Where_and_fields_take_the_same_names()
    {
        string List(params string[] args) => string.Join("|", game.Find(["--type", "LMSW", .. args, "--tsv"]).Out.TrimEnd('\n').Split('\n').Skip(1).Select(l => string.Join("/", l.Split('\t').Where((_, i) => i == 1 || i > 4))));
        // any row matches, letter case doesn't count, and a link goes by its EditorID
        Assert.Equal("P_Swap/a.mat; c.mat", List("--where", "refl.entries.KEY = c.mat"));
        Assert.Equal("P_Everything/P_Parent [000801:Base.esm]", List("--where", "REFL.Owner = P_Parent"));
        Assert.Contains("REFL.Owner: P_Parent [000801:Base.esm]", game.Find("--type", "LMSW", "--where", "REFL.Owner exists").Out);
        Assert.Equal("P_Everything/1; 2", List("--where", "REFL.ByName.Value.x = 2"));
        Assert.Equal("P_Everything", List("--where", "REFL.Points.Class = Test::Curve").Split('/')[0]);
        Assert.Equal("P_Swap/P_Keyword [000800:Base.esm]", List("--fields", "REFL.Keywords", "--where", "EditorID = P_Swap"));
        Assert.Equal("P_Large", List("--where", "REFL.Entries.OverrideMaterialPath = changed.mat", "--where", "REFL.Entries.Key ~ material1999").Split('/')[0]);
        // the names print as the data has them, and a list is an array
        using var j = JsonDocument.Parse(game.Find("--type", "LMSW", "--where", "EditorID = P_Swap", "--fields", "refl.entries.overridematerialpath", "--json").Out);
        Assert.Equal(["changed.mat", "d.mat"], j.RootElement.GetProperty("matches")[0].GetProperty("values").GetProperty("REFL.Entries.OverrideMaterialPath").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal("P_Swap/P_Keyword [000800:Base.esm]|P_Same/P_Keyword [000800:Base.esm]", List("--where", "REFL.Keywords has P_Keyword"));
        // a link's number goes by the masters of the plugin that has the winning copy
        Assert.Equal("P_Added/P_ModKeyword [000800:Mod.esm]", List("--where", "EditorID = P_Added", "--fields", "REFL.Keywords"));
        // a list is one also when its path goes through no other
        using var list = JsonDocument.Parse(game.Find("--type", "LMSW", "--where", "EditorID = P_Swap", "--fields", "REFL.Keywords", "--json").Out);
        Assert.Equal(JsonValueKind.Array, list.RootElement.GetProperty("matches")[0].GetProperty("values").GetProperty("REFL.Keywords").ValueKind);
        // a nested one, in a component
        Assert.Contains("P_Inside", game.Find("--type", "MISC", "--where", "Components.PCCC.Entries.Key = in.mat").Out);
    }

    [Theory]
    [InlineData("REFL.Entries.Key.Foo", "REFL.Entries.Key is text and has no parts: leave out \".Foo\"")]
    [InlineData("refl.entries.key.Length", "REFL.Entries.Key is text and has no parts: leave out \".Length\"")]   // .NET's own name for something else
    [InlineData("REFL.Keywords.Keyword.Name", "REFL.Keywords is a link and has no parts: leave out \".Keyword.Name\"")]
    [InlineData("REFL.Entries.KeyMaterialPathForm.Foo", "REFL.Entries.KeyMaterialPathForm is a link and has no parts: leave out \".Foo\"")]   // none in every record
    [InlineData("REFL.Count.Foo", "REFL.Count is a number and has no parts")]
    [InlineData("REFL.Yes.Foo", "REFL.Yes is a true/false value and has no parts")]
    public void A_single_value_has_no_parts(string path, string why)
    {
        foreach (var args in new[] { new[] { "--where", $"{path} != x" }, ["--where", $"{path} exists"], ["--fields", path, "--editorid-match", "P_"] })
        {
            var (code, o, err) = game.Find(["--type", "LMSW", .. args]);
            Assert.True(code == 2, o + err);
            Assert.Contains($"\n{why}", err);
        }
    }

    [Fact]
    public void A_value_in_one_record_doesnt_refuse_the_parts_that_another_one_has_there()
    {
        var f = FindWhere.Parse("REFL.Any.x exists", out _)!;
        Assert.Null(FindWhere.Check("LMSW", [f]));
        f.Note(1, new([], ["Any"]));
        f.NoteSingle(2, typeof(float));
        Assert.Equal("a number", f.Single);
        f.Note(2, new([], ["x"]));
        f.NoteSingle(3, typeof(PackedLink));   // the path ends here
        Assert.Null(f.Single);
    }

    [Fact]
    public void A_block_that_cant_be_read_has_no_parts_of_its_bytes()
    {
        var f = FindWhere.Parse("REFL.Length exists", out _)!;
        Assert.Null(FindWhere.Check("LMSW", [f]));
        var unread = new LayeredMaterialSwap(FormKey.Factory("000800:A.esm"), StarfieldRelease.Starfield) { REFL = (byte[])[.. "BETH"u8, 1, 2, 3] };
        Assert.Empty(FindWhere.Values(f, [(null!, unread)])!);
    }

    [Fact]
    public void A_name_that_no_record_has_is_refused_with_the_names_there()
    {
        foreach (var args in new[] { new[] { "--where", "REFL.Entries.Keys = a.mat" }, ["--fields", "REFL.Entries.Keys"] })
        {
            var (code, o, err) = game.Find(["--type", "LMSW", "--editorid-match", "P_Swap", .. args]);
            Assert.Equal(2, code);
            Assert.Contains("no LMSW record here has a part \"Keys\" in REFL.Entries. The parts there: Key, KeyMaterialPathForm, OverrideMaterialPath, Properties", err);
            Assert.DoesNotContain("P_Swap", o);
        }
        // also when no record gets as far as that name
        foreach (var args in new[] { new[] { "--fields", "REFL.Entries.Keys" }, ["--where", "REFL.Entries.Keys = a.mat"] })
            Assert.Contains("has a part \"Keys\"", game.Find(["--type", "LMSW", "--where", "EditorID = NoSuchSwap", .. args]).Err);
        // a difference block lists the parts it can hold; one that this record leaves out is no wrong name
        Assert.Equal(1, game.Find("--type", "ATMO", "--where", "ReflectionDiff.Settings.Misc.Night exists").Code);
    }

    [Fact]
    public void Small_parts_of_reading_packed_data()
    {
        var (small, large) = (PackedBlock.Swap([]), PackedGame.LargeSwap("x.mat"));
        Assert.Equal(1, PackedData.LargeAt([("PCCC", small), ("REFL", large)]));
        Assert.Equal(1, PackedData.LargeAt([("DATA", new byte[70000]), ("REFL", large)]));
        Assert.Equal(-1, PackedData.LargeAt([("REFL", small), ("DATA", new byte[70000])]));
        Assert.Equal(new PackedLink(game.Keyword), new PackedLink(game.Keyword));
        Assert.NotEqual(new PackedLink(game.Keyword), new PackedLink(game.Swap));
        // only find goes on into a block by itself; a spec doesn't
        var field = FindWhere.ParseFields(["REFL.Entries"], out _)!;
        Assert.Null(FindWhere.Check("LMSW", field, "--fields"));
        Assert.NotNull(FindWhere.Check("LMSW", field, "a spec"));
    }

    [Fact]
    public void Versions_shows_what_changed_inside_a_block()
    {
        string Changes(string record) => string.Join("|", game.Find(record, "--versions").Out.Split('\n').SkipWhile(l => !l.Contains("2. Mod.esm")).Skip(1).TakeWhile(l => l.StartsWith("     ", StringComparison.Ordinal)).Select(l => l.Trim()));
        Assert.Equal("REFL.Entries[0].OverrideMaterialPath: changed: b.mat -> changed.mat|REFL.Entries[1].KeyMaterialPathForm: removed: 000800:Base.esm", Changes("P_Swap"));
        Assert.Equal("ReflectionDiff.Settings.Height: changed: 95000 -> 5", Changes("P_Atmo"));
        Assert.Equal("ReflectionDiff.Settings.Height: removed: 6|ReflectionDiff.Settings.Width: added: 7", Changes("P_Parts"));
        Assert.Equal("REFL.Entries[1999].OverrideMaterialPath: changed: new1999.mat -> changed.mat", Changes("P_Large"));
        Assert.Equal("Components[0].PCCC.Entries[0].OverrideMaterialPath: changed: side.mat -> outside.mat", Changes("P_Inside"));
        // the same values in other bytes: the bytes are what differs, so they are shown
        Assert.StartsWith("REFL: changed: ", Changes("P_Empty"));
        Assert.StartsWith("REFL: changed: ", Changes("P_Same"));
        // one side without a block
        Assert.StartsWith("REFL: added: ", Changes("P_Added"));
        Assert.DoesNotContain("66; 69", Changes("P_Added") + Changes("P_Gone"));
        Assert.StartsWith("REFL: removed: ", Changes("P_Gone"));
        // one side that can't be read
        Assert.StartsWith("REFL: changed: [66; 69; 84; 72; 1; 2; 3] -> [66; 69; 84; 72; ", Changes("P_Broken"));
    }

    /// <summary>0.43.0: --every-field finds between the same two copies what --versions lists.</summary>
    [Fact]
    public void Every_field_shows_what_differs_inside_a_block()
    {
        string Lines(string record) => string.Join("|", game.Find(record, "--compare", "Base.esm", "--every-field").Out.Split('\n').Where(l => l.StartsWith("      ", StringComparison.Ordinal)).Select(l => l.Trim()));
        Assert.StartsWith("REFL.Entries[0].OverrideMaterialPath: \"b.mat\" -> \"changed.mat\"|REFL.Entries[1].KeyMaterialPathForm: P_Keyword [000800:Base.esm] -> ", Lines("P_Swap"));
        Assert.Equal("ReflectionDiff.Settings.Height: 95000 -> 5", Lines("P_Atmo"));
        // Mutagen reads this one as empty: the files have it, and it isn't listed once more as their bytes
        Assert.Equal("REFL.Entries[1999].OverrideMaterialPath: \"new1999.mat\" -> \"changed.mat\"", Lines("P_Large"));
        // the same values in other bytes
        Assert.StartsWith("REFL: [66; 69; 84; 72", Lines("P_Same"));
        // one side that can't be read
        Assert.Contains("REFL", Lines("P_Broken"));
    }

    [Fact]
    public void Diff_and_summary_go_on_giving_packed_data_as_bytes()
    {
        using var data = new GameData(game.Data);
        var (a, b) = (data.Open("Base.esm").MiscItems.Single(i => i.FormKey == game.Inside).Components, data.Open("Mod.esm").MiscItems.Single(i => i.FormKey == game.Inside).Components);
        string Path(TriageDetail detail) => Assert.Single(detail.Field(typeof(IMiscItemGetter).GetProperty("Components")!, a, b, null).Lines).Path;
        Assert.Equal("Components[0].PCCC", Path(new()));
        Assert.Equal("Components[0].PCCC.Entries[0].OverrideMaterialPath", Path(new() { Packed = true }));
    }

    [Fact]
    public void A_records_own_FormKey_prints_without_hidden_characters() =>
        Assert.Equal("000800:Bad\\u202ename.esm", FindTree.LeafText(new FormKey(new ModKey("Bad\u202Ename", ModType.Master), 0x800), null, out _));
}
