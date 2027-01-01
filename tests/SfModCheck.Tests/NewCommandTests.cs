// `new` (0.43.0): a plugin with nothing in it. Its header was compared with those of the official plugins.
using System.Text;
using Xunit;

namespace SfModCheck.Tests;

public sealed class NewCommandTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("smc-new-").FullName;
    public void Dispose() => Directory.Delete(dir, true);

    string At(string name) => Path.Combine(dir, name);
    (int Code, string Stdout, string Stderr) New(string name, params string[] args) => ExeTests.RunSplit(["new", At(name), .. args]);

    void Refused(string result, string advice, string name, params string[] args)
    {
        var (code, stdout, stderr) = New(name, args);
        Assert.True(code == 2, stdout + stderr);
        Assert.Contains("RESULT: " + result, stdout);
        Assert.Contains(advice, stderr);
    }

    static byte[] Field(string type, params byte[] data) => [.. Encoding.ASCII.GetBytes(type), (byte)data.Length, 0, .. data];

    [Theory]
    [InlineData("Mod.esm", 0x001, "a full")]
    [InlineData("Mod.esp", 0x101, "a light", "--light")]
    [InlineData("MOD.ESM", 0x401, "a medium", "--medium")]
    public void The_plugin_is_a_header_and_nothing_else(string name, uint flags, string type, params string[] args)
    {
        var (code, stdout, stderr) = New(name, args);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains($"new plugin: {At(name)}, {type} plugin with the master flag, no records and no masters", stdout);
        Assert.Contains($"RESULT: MADE ({name})", stdout);
        byte[] fields = [.. Field("HEDR", [0x8F, 0xC2, 0x75, 0x3F, 0, 0, 0, 0, 0, 8, 0, 0]), .. Field("CNAM", "DEFAULT\0"u8.ToArray()), .. Field("INCC", 0, 0, 0, 0)];
        Assert.Equal((byte[])[.. "TES4"u8, (byte)fields.Length, 0, 0, 0, .. BitConverter.GetBytes(flags), 0, 0, 0, 0, 0, 0, 0, 0, 0x46, 2, 0, 0, .. fields], File.ReadAllBytes(At(name)));
        Assert.Contains("RESULT: OK, 0 errors, 0 warnings", ExeTests.RunSplit("check", At(name), "--data", dir).Stdout);
    }

    [Fact]
    public void The_texts_are_stored_as_edit_stores_them()
    {
        var (code, stdout, _) = New("Mod.esm", "--author", "Zoë", "--description", "Żółw");
        Assert.Equal(0, code);
        Assert.Contains("WARNING: the description is stored as UTF-8", stdout);
        Assert.Contains("RESULT: MADE (Mod.esm; 1 warning about the texts)", stdout);
        var fields = Subrecords.Parse(File.ReadAllBytes(At("Mod.esm")).AsSpan(24), out _);
        Assert.Equal(["HEDR", "CNAM", "SNAM", "INCC"], fields.Select(f => f.Type));
        Assert.Equal(("Zoë\0", "Żółw\0"), (Encoding.Latin1.GetString(fields[1].Data), Encoding.UTF8.GetString(fields[2].Data)));
    }

    [Fact]
    public void A_file_that_is_there_stays()
    {
        File.WriteAllText(At("Mod.esm"), "mine");
        Refused("REFUSED (", "Give a new file name, or move the old file away first.", "Mod.esm");
        Assert.Equal("mine", File.ReadAllText(At("Mod.esm")));
        Directory.CreateDirectory(At("Folder.esm"));
        Refused("REFUSED (", "already exists, and new never overwrites a file.", "Folder.esm");
    }

    [Theory]
    [InlineData("Mod.esl", "isn't named like a plugin: the name must end in .esm or .esp.")]
    [InlineData("Mod", "isn't named like a plugin: the name must end in .esm or .esp.")]
    [InlineData("My-Starfield.esm", "Starfield removes such names from Plugins.txt")]
    [InlineData("BlueprintShips-Mine.esm", "Starfield removes such names from Plugins.txt")]
    [InlineData("Starfield.esm", "Starfield.esm is the name of one of the game's own plugins, and one Data folder can't hold both.")]
    [InlineData("sfbgs003.ESM", "sfbgs003.ESM is the name of one of the game's own plugins")]
    [InlineData("None/Mod.esm", "Make the folder first")]
    public void A_name_that_is_refused(string name, string advice)
    {
        Refused("REFUSED (", advice, name);
        Assert.Empty(Directory.GetFileSystemEntries(dir));
    }

    /// <summary>As `edit --out` refuses them.</summary>
    [WindowsFact]
    public void A_file_stream_and_a_path_that_cant_be_checked_are_refused()
    {
        Refused("REFUSED (", "has a ':' after the drive, which writes into another file or folder (an NTFS stream).", "Mod.esm:Other.esm");
        Refused("REFUSED (", "has a ':' after the drive", @"Folder::$INDEX_ALLOCATION\Mod.esm");
        Refused("REFUSED (", "so it can't be told where new would write.", @"\\?\GLOBALROOT\Device\Nowhere\Mod.esm");
        Assert.Empty(Directory.GetFileSystemEntries(dir));
    }

    [WindowsFact]
    public void A_character_that_no_file_name_can_have_is_named()
    {
        Refused("REFUSED (", "a*b.esm has the character * in its name, which a file's name can't have.", "a*b.esm");
        Assert.Empty(Directory.GetFileSystemEntries(dir));
    }

    [Theory]
    [InlineData("CANNOT MAKE (--light with --medium)", "a plugin has one type", "--light", "--medium")]
    [InlineData("CANNOT MAKE (bad arguments", "new makes one plugin per run", "Other.esm")]
    [InlineData("CANNOT MAKE (bad arguments", "--author needs the author's name after it", "--author")]
    [InlineData("CANNOT MAKE (bad arguments", "give --author once: a plugin has one author text.", "--author", "A", "--author", "B")]
    [InlineData("CANNOT MAKE (bad arguments", "give --description once: a plugin has one description.", "--description", "A", "--description", "B")]
    [InlineData("REFUSED (sf-mod-check patch is the author", "Give another name.", "--author", "sf-mod-check patch")]
    public void Wrong_arguments(string result, string advice, params string[] args)
    {
        Refused(result, advice, "Mod.esm", args);
        Assert.Empty(Directory.GetFileSystemEntries(dir));
    }

    [Fact]
    public void Without_a_name_it_says_how()
    {
        var (code, stdout, stderr) = ExeTests.RunSplit("new");
        Assert.Equal(2, code);
        Assert.Contains("RESULT: CANNOT MAKE (no plugin name given)", stdout);
        Assert.Contains("new needs the plugin to make, for example: sf-mod-check new MyMod.esm", stderr);
        (code, stdout, _) = ExeTests.RunSplit("new", "--help");
        Assert.Equal((0, NewCommand.Usage), (code, stdout.Trim().ReplaceLineEndings("\n")));
    }
}
