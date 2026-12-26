using System.Runtime.InteropServices;

namespace SfModCheck;

/// <summary>0.28.1 (Round 3, C2 and A4): the one refusal for a file the user names with --out (text, scenes, voice-lines),
/// --json (patch check) or --log (every command, 0.29.0). A typo there must not destroy a mod: a plugin, archive, string
/// file, script, DLL, program, .ini or loose asset name, a file stream and a folder are refused. Windows drops a name's
/// trailing dots and spaces when it opens the file, so the name is read from the full path as Windows will open it.
/// 0.29.0 (Round 3 leftovers): symbolic links and junctions are followed (the real path's name is checked too), and an
/// existing file whose first bytes are a plugin, archive, script, program or texture is refused whatever its name, which
/// also catches a hard link to one.</summary>
static class OutGuard
{
    static readonly HashSet<string> ModFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".esm", ".esp", ".esl", ".ba2", ".zip", ".7z", ".rar", ".strings", ".dlstrings", ".ilstrings", ".pex", ".psc", ".dll",
        ".exe", ".ini",
        // loose assets a mod ships in Data
        ".nif", ".mesh", ".dds", ".mat", ".wem", ".wav", ".xwm", ".lip", ".ffxanim", ".hkx", ".bk2", ".swf", ".gfx", ".morph",
        ".rig", ".bto", ".btr", ".agx", ".afx", ".bgsm", ".bgem",
    };

    const StringComparison PathCase = StringComparison.OrdinalIgnoreCase;

    /// <summary>The message to print and the short reason for the RESULT line, or null when the name is fine.
    /// <paramref name="what"/> is what the option writes ("a text or JSON file"), <paramref name="example"/> a good name.</summary>
    public static (string Message, string Why)? Problem(string outFile, string option, string what, string example)
    {
        string full;
        try { full = Path.GetFullPath(outFile); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ($"{option} {SafeText.OneLine(outFile)} isn't a usable path ({SafeText.OneLine(e.Message)}): give a file name, such as {example}.",
                    $"{option} isn't a usable path");
        }
        if (NameProblem(full, option, what, example, outFile, null) is { } p) return p;
        if (Directory.Exists(outFile))
            return ($"{option} {SafeText.OneLine(outFile)} is a folder: give a file name, such as {SafeText.OneLine(Path.Combine(outFile, example))}.",
                    $"{option} is a folder");
        // 0.29.0: where the name really goes, through every link on the way
        if (DiffCommand.RealPath(outFile, out var whyNot, out var kind) is not { } real)
            return ($"{option} {SafeText.OneLine(full)} can't be checked: {SafeText.OneLine(whyNot ?? "its real path can't be worked out")}. " +
                    $"{DiffCommand.PathHint(kind, option)}, such as {example}.", $"{option} can't be checked");
        if (!string.Equals(real, full, PathCase))
        {
            if (NameProblem(real, option, what, example, outFile, real) is { } q) return q;
            if (Directory.Exists(real))
                return ($"{option} {SafeText.OneLine(outFile)} is a link to the folder {SafeText.OneLine(real)}: give a file name, such as {example}.",
                        $"{option} is a folder");
        }
        if (ContentKind(real) is { } found)
            return ($"{option} {SafeText.OneLine(outFile)} is already {found} (by its first bytes), and {what} would overwrite it: give another file name, such as {example}.",
                    $"{option} names a mod file");
        // 0.31.0 (Round 4 A1): a mistyped --log naming the load order's Plugins.txt (or the copy given with --plugins)
        // emptied it before the run read it, so an existing list of plugins is refused by its lines, whatever its name
        if (IsLoadOrderList(real))
            return ($"{option} {SafeText.OneLine(outFile)} is already a load order (a Plugins.txt list of plugins, by its lines), and {what} would overwrite it: give another file name, such as {example}.",
                    $"{option} names a load order");
        if (VortexOrder.IsExport(real))
            return ($"{option} {SafeText.OneLine(outFile)} is already a Vortex export (a load order or a modlist, by its entries), and {what} would overwrite it: give another file name, such as {example}.",
                    $"{option} names a Vortex export");
        return null;
    }

    /// <summary>True for an existing file of at most 1 MB whose lines are all blank, comments (#) or plugin names with
    /// an optional leading * (a Plugins.txt), with at least one plugin name. Anything else, or a file that can't be
    /// read, is false.</summary>
    internal static bool IsLoadOrderList(string path)
    {
        string text;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0 || info.Length > 1_000_000) return false;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs, new System.Text.UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
            text = sr.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        if (text.Contains('\0')) return false;
        var plugins = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith('*')) line = line[1..];
            var ext = Path.GetExtension(line);
            if (!BuildKit.GameData.IsPlainPluginName(line) || !(ext.Equals(".esm", PathCase) || ext.Equals(".esp", PathCase) || ext.Equals(".esl", PathCase)))
                return false;
            plugins++;
        }
        return plugins > 0;
    }

    /// <summary>The name checks: a mod file extension or a ':' (a file stream). <paramref name="real"/> is the link's
    /// target when the name was reached through a link, for the message.</summary>
    static (string Message, string Why)? NameProblem(string full, string option, string what, string example, string typed, string? real)
    {
        var name = Path.GetFileName(full).TrimEnd('.', ' ');
        var ext = Path.GetExtension(name.Split(':')[0]);
        var via = real is null ? "" : $" ({SafeText.OneLine(typed)} is a link to {SafeText.OneLine(real)})";
        if (ModFileExtensions.Contains(ext))
            return ($"{option} writes {what}, not a {SafeText.OneLine(ext)} file{via}: give it a name such as {example}.", $"{option} names a mod file");
        if (name.Contains(':'))
            return ($"{option} {SafeText.OneLine(typed)} names a file stream (a colon in the file name){via}: give a plain file name, such as {example}.",
                    $"{option} names a file stream");
        return null;
    }

    /// <summary>What an existing file is by its first bytes (a plugin, an archive, a compiled script, a program or DLL, a
    /// texture or a mesh), or null for anything else, a file that doesn't exist or one that can't be read.</summary>
    internal static string? ContentKind(string path)
    {
        var b = new byte[20];
        int n;
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            n = fs.Read(b, 0, b.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        bool Starts(params byte[] m) => n >= m.Length && b.AsSpan(0, m.Length).SequenceEqual(m);
        if (Starts((byte)'T', (byte)'E', (byte)'S', (byte)'4')) return "a plugin";
        if (Starts((byte)'B', (byte)'T', (byte)'D', (byte)'X')) return "a .ba2 archive";
        if (Starts((byte)'P', (byte)'K', 3, 4) || Starts((byte)'P', (byte)'K', 5, 6)) return "a .zip archive";
        if (Starts((byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C)) return "a .7z archive";
        if (Starts((byte)'R', (byte)'a', (byte)'r', (byte)'!')) return "a .rar archive";
        if (Starts(0xFA, 0x57, 0xC0, 0xDE) || Starts(0xDE, 0xC0, 0x57, 0xFA)) return "a compiled script (.pex)";
        if (Starts((byte)'M', (byte)'Z')) return "a program or DLL";
        if (Starts((byte)'D', (byte)'D', (byte)'S', (byte)' ')) return "a texture (.dds)";
        if (Starts("Gamebryo File Format"u8.ToArray())) return "a mesh (.nif)";
        return null;
    }

    /// <summary>True when two paths name the same file, with links followed (the typed full paths are compared when
    /// either can't be resolved). Letter case is ignored, so a refusal can only be too careful. 0.29.0 (PMTW6 shared
    /// test set 1): two existing files are also compared by their file ID, which catches a hard link (a second name of
    /// the same file) on Windows and Linux.</summary>
    public static bool SameFile(string a, string b)
    {
        try
        {
            var ra = DiffCommand.RealPath(a) ?? Path.GetFullPath(a);
            var rb = DiffCommand.RealPath(b) ?? Path.GetFullPath(b);
            if (string.Equals(ra, rb, PathCase)) return true;
            return FileId(ra) is { } ia && FileId(rb) is { } ib && ia == ib;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    /// <summary>An existing file's identity (volume and file index on Windows, device and inode on Linux), or null for a
    /// folder, a file that doesn't exist or can't be opened, or another system.</summary>
    internal static (ulong Volume, ulong Index)? FileId(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            if (OperatingSystem.IsWindows())
            {
                using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (!GetFileInformationByHandle(h, out var info)) return null;
                return (info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
            }
            return UnixFileId(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationLow, CreationHigh, LastAccessLow, LastAccessHigh, LastWriteLow, LastWriteHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh, FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, out ByHandleFileInformation info);

    /// <summary>glibc's stat(), looked up at run time so a system without it (an old glibc, musl, macOS) gets null instead
    /// of a load error. On 64-bit Linux (x64 and arm64) struct stat starts with the 8-byte st_dev and the 8-byte st_ino.</summary>
    static readonly Lazy<IntPtr> LibcStat = new(() =>
        OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64
        && NativeLibrary.TryLoad("libc.so.6", out var lib) && NativeLibrary.TryGetExport(lib, "stat", out var fn) ? fn : IntPtr.Zero);

    static unsafe (ulong, ulong)? UnixFileId(string path)
    {
        var fn = LibcStat.Value;
        if (fn == IntPtr.Zero) return null;
        var name = System.Text.Encoding.UTF8.GetBytes(path + "\0");
        var buf = new byte[256];   // struct stat is 144 bytes on x64 and 128 on arm64
        fixed (byte* n = name)
        fixed (byte* b = buf)
            if (((delegate* unmanaged<byte*, byte*, int>)fn)(n, b) != 0) return null;
        return (BitConverter.ToUInt64(buf, 0), BitConverter.ToUInt64(buf, 8));
    }

    /// <summary>The refusal for an output file that is the same file as another file of the run (--out and --log, or
    /// patch check's --json and its manifest), or null.</summary>
    public static (string Message, string Why)? Same(string outFile, string option, string other, string otherWhat, string example)
    {
        if (!SameFile(outFile, other)) return null;
        return ($"{option} {SafeText.OneLine(outFile)} is the same file as {otherWhat}, and writing it would overwrite that: give {option} another file, such as {example}.",
                $"{option} is the same file as {otherWhat}");
    }
}
