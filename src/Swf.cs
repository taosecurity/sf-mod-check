// Menu files (0.32.0): our own small reader for Flash SWF files and Scaleform GFX files (the same format under another
// signature), written from Adobe's published "SWF File Format Specification" (version 19) and "ActionScript Virtual
// Machine 2 Overview"; no code from other SWF tools. Design: NOTES.md "0.32.0 (unreleased): menu files (SWF) in triage".
// It unpacks a file stored plain (FWS, GFX), zlib-compressed (CWS, CFX) or LZMA-compressed (ZWS), reads the header and
// walks the tags for what a person comparing two menu files needs: the frame rate, the class names of the ActionScript 3
// code (DoABC), its constant pool strings, the SymbolClass, ExportAssets and ImportAssets names, the FileAttributes
// UseNetwork flag, and whether there is ActionScript 2 code (DoAction), which it doesn't read. Read-only; everything it
// reads is untrusted, so every count and length is checked against what is left, and the unpacked size is capped.
using System.IO.Compression;
using System.Text;
using SharpCompress.Compressors.LZMA;

namespace SfModCheck;

public sealed class SwfFile
{
    /// <summary>"FWS", "CWS", "ZWS", "GFX" or "CFX".</summary>
    public string Signature { get; private init; } = "";
    /// <summary>How the file is stored: "plain", "zlib" or "LZMA".</summary>
    public string Stored => Signature switch { "CWS" or "CFX" => "zlib", "ZWS" => "LZMA", _ => "plain" };
    public byte Version { get; private init; }
    /// <summary>The whole file unpacked, its signature set to FWS (or GFX), so two copies stored differently compare.</summary>
    public byte[] Unpacked { get; private init; } = [];
    public double FrameRate { get; private set; }
    public int FrameCount { get; private set; }
    public int Tags { get; private set; }
    public bool UseNetworkFlag { get; private set; }
    public bool HasActionScript2 { get; private set; }
    public int AbcBlocks { get; private set; }
    /// <summary>Full class names ("package.Class", or "Class" in the top package) of the ActionScript 3 code.</summary>
    public SortedSet<string> Classes { get; } = new(StringComparer.Ordinal);
    /// <summary>SymbolClass and ExportAssets names, and the names ImportAssets imports.</summary>
    public SortedSet<string> Symbols { get; } = new(StringComparer.Ordinal);
    /// <summary>The files ImportAssets imports from (as written: "fonts_en.swf", or a web address).</summary>
    public SortedSet<string> Imports { get; } = new(StringComparer.Ordinal);
    /// <summary>Every string of the code's constant pools.</summary>
    public HashSet<string> Strings { get; } = new(StringComparer.Ordinal);
    /// <summary>The strings used as namespace names (package names and the like, "http://adobe.com/AS3/2006/builtin").</summary>
    public HashSet<string> NamespaceStrings { get; } = new(StringComparer.Ordinal);
    /// <summary>What couldn't be read (a tag or code block that stops early); empty when all was.</summary>
    public List<string> Problems { get; } = new();

    public static readonly string[] Signatures = ["FWS", "CWS", "ZWS", "GFX", "CFX"];

    /// <summary>The names that make or open a network connection, or hand a link to the browser (flash.net and
    /// flash.system). Matched as a whole constant-pool string or its last part after '.' or ':'.</summary>
    public static readonly string[] NetworkNames =
    [
        "URLLoader", "URLRequest", "URLStream", "sendToURL", "navigateToURL", "Socket", "SecureSocket", "XMLSocket", "DatagramSocket",
        "ServerSocket", "NetConnection", "NetStream", "LocalConnection", "FileReference", "FileReferenceList", "loadPolicyFile",
    ];

    /// <summary>The address schemes a string must start with to count as a web address.</summary>
    public static readonly string[] UrlSchemes = ["http://", "https://", "ftp://", "rtmp://", "rtmps://", "ws://", "wss://"];

    /// <summary>True when the bytes start with one of the signatures (a quick look; Read checks the rest).</summary>
    public static bool LooksLikeSwf(ReadOnlySpan<byte> b) =>
        b.Length >= 8 && Signatures.Contains(Encoding.ASCII.GetString(b[..3]));

    /// <summary>Reads a menu file. Throws InvalidDataException when it isn't one, or when it unpacks to more than
    /// maxUnpacked bytes or can't be unpacked (marked by SwfLimit when its header gives a size over maxUnpacked).</summary>
    public static SwfFile Read(byte[] file, long maxUnpacked)
    {
        if (file.Length < 8) throw new InvalidDataException("too short for a SWF header (8 bytes)");
        var sig = Encoding.ASCII.GetString(file, 0, 3);
        if (!Signatures.Contains(sig)) throw new InvalidDataException($"it doesn't start with a SWF signature (FWS, CWS, ZWS, GFX or CFX)");
        var version = file[3];
        long declared = BitConverter.ToUInt32(file, 4);
        if (declared < 8) throw new InvalidDataException($"its header gives a length of {declared} bytes, less than the header itself");
        if (declared > maxUnpacked) throw SwfLimit.Error($"its header gives an unpacked size of {declared:N0} bytes, more than the {maxUnpacked:N0} read");
        byte[] unpacked;
        switch (sig)
        {
            case "FWS": case "GFX":
                unpacked = (byte[])file.Clone();
                break;
            case "CWS": case "CFX":
                unpacked = Inflate(file, (int)declared);
                break;
            default:   // ZWS: u32 LZMA data size at 8, 5 property bytes at 12, the data from 17
                if (file.Length < 17) throw new InvalidDataException("too short for an LZMA SWF header (17 bytes)");
                unpacked = Unlzma(file, (int)declared);
                break;
        }
        unpacked[0] = (byte)(sig is "GFX" or "CFX" ? 'G' : 'F');
        unpacked[1] = (byte)(sig is "GFX" or "CFX" ? 'F' : 'W');
        unpacked[2] = (byte)(sig is "GFX" or "CFX" ? 'X' : 'S');
        var swf = new SwfFile { Signature = sig, Version = version, Unpacked = unpacked };
        if (unpacked.Length != declared)
            swf.Problems.Add($"its header gives {declared:N0} bytes unpacked, but it unpacks to {unpacked.Length:N0}");
        swf.ReadBody();
        return swf;
    }

    static byte[] Inflate(byte[] file, int declared)
    {
        var o = new byte[declared];
        Array.Copy(file, 0, o, 0, 8);
        int got = 8;
        try
        {
            using var z = new ZLibStream(new MemoryStream(file, 8, file.Length - 8), CompressionMode.Decompress);
            int n;
            while (got < o.Length && (n = z.Read(o, got, o.Length - got)) > 0) got += n;
        }
        catch (Exception e) when (e is InvalidDataException or IOException) { if (got == 8) throw new InvalidDataException($"its zlib data can't be unpacked ({e.Message})"); }
        return got == o.Length ? o : o[..got];
    }

    static byte[] Unlzma(byte[] file, int declared)
    {
        var o = new byte[declared];
        Array.Copy(file, 0, o, 0, 8);
        int got = 8;
        try
        {
            var props = file[12..17];
            // the dictionary never needs to be larger than what it unpacks to; a crafted size (up to 4 GB) would
            // otherwise be allocated as it stands
            var dict = BitConverter.ToUInt32(props, 1);
            var most = (uint)Math.Max(declared, 1 << 12);
            if (dict > most) BitConverter.GetBytes(most).CopyTo(props, 1);
            using var s = LzmaStream.Create(props, new MemoryStream(file, 17, file.Length - 17), file.Length - 17, declared - 8, leaveOpen: false);
            int n;
            while (got < o.Length && (n = s.Read(o, got, o.Length - got)) > 0) got += n;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or InvalidOperationException
                                     or SharpCompress.Common.SharpCompressException)
        {
            if (got == 8) throw new InvalidDataException($"its LZMA data can't be unpacked ({e.Message})");
        }
        return got == o.Length ? o : o[..got];
    }

    // ---------------------------------------------------------------- tags

    void ReadBody()
    {
        var b = Unpacked;
        int pos = 8;
        if (b.Length < 9) { Problems.Add("it ends inside the header"); return; }
        int nbits = b[8] >> 3;
        pos += (5 + 4 * nbits + 7) / 8;
        if (pos + 4 > b.Length) { Problems.Add("it ends inside the header"); return; }
        FrameRate = BitConverter.ToUInt16(b, pos) / 256.0;
        FrameCount = BitConverter.ToUInt16(b, pos + 2);
        pos += 4;
        WalkTags(b, pos, b.Length, inSprite: false);
    }

    void WalkTags(byte[] b, int pos, int end, bool inSprite)
    {
        while (pos < end)
        {
            if (pos + 2 > end) { Problems.Add($"a tag header at offset {pos:N0} runs past the end"); return; }
            int codeLen = BitConverter.ToUInt16(b, pos);
            pos += 2;
            int code = codeLen >> 6;
            long len = codeLen & 0x3F;
            if (len == 0x3F)
            {
                if (pos + 4 > end) { Problems.Add($"a tag header at offset {pos - 2:N0} runs past the end"); return; }
                len = BitConverter.ToUInt32(b, pos);
                pos += 4;
            }
            if (len > end - pos) { Problems.Add($"tag {code} at offset {pos:N0} says it is {len:N0} bytes long, more than is left"); return; }
            if (!inSprite) Tags++;
            var body = new ReadOnlySpan<byte>(b, pos, (int)len);
            try { Tag(code, body, b, pos, inSprite); }
            catch (Exception e) when (e is InvalidDataException or ArgumentOutOfRangeException or IndexOutOfRangeException)
            {
                Problems.Add($"tag {code} at offset {pos:N0} couldn't be read ({e.Message})");
            }
            pos += (int)len;
            if (code == 0) return;   // End
        }
    }

    void Tag(int code, ReadOnlySpan<byte> t, byte[] b, int at, bool inSprite)
    {
        switch (code)
        {
            case 12: case 59:   // DoAction, DoInitAction
                HasActionScript2 = true;
                break;
            case 39 when !inSprite:   // DefineSprite: id, frame count, then its own tags (DoAction can sit there)
                if (t.Length >= 4) WalkTags(b, at + 4, at + t.Length, inSprite: true);
                break;
            case 69:   // FileAttributes: UseNetwork is the lowest bit of the first byte
                if (t.Length >= 1) UseNetworkFlag = (t[0] & 0x01) != 0;
                break;
            case 76: case 56:   // SymbolClass, ExportAssets: u16 count, then (u16 id, string name)
            {
                int p = 0;
                int n = U16(t, ref p);
                for (int i = 0; i < n; i++) { U16(t, ref p); Symbols.Add(CString(t, ref p)); }
                break;
            }
            case 57: case 71:   // ImportAssets, ImportAssets2: string url, (71: two reserved bytes), u16 count, (u16 id, string name)
            {
                int p = 0;
                var url = CString(t, ref p);
                if (url != "") Imports.Add(url);
                if (code == 71) p += 2;
                int n = U16(t, ref p);
                for (int i = 0; i < n; i++) { U16(t, ref p); Symbols.Add(CString(t, ref p)); }
                break;
            }
            case 82:   // DoABC: u32 flags, string name, then the ABC block
            {
                int p = 4;
                if (t.Length < 4) throw new InvalidDataException("too short");
                CString(t, ref p);
                Abc(t[p..]);
                break;
            }
            case 72:   // DoABC without flags and name
                Abc(t);
                break;
        }
    }

    static int U16(ReadOnlySpan<byte> t, ref int p)
    {
        if (p + 2 > t.Length) throw new InvalidDataException("ends early");
        int v = t[p] | t[p + 1] << 8;
        p += 2;
        return v;
    }

    static string CString(ReadOnlySpan<byte> t, ref int p)
    {
        if (p > t.Length) throw new InvalidDataException("ends early");
        int i = t[p..].IndexOf((byte)0);
        if (i < 0) throw new InvalidDataException("a name has no end");
        var s = Encoding.UTF8.GetString(t.Slice(p, i));
        p += i + 1;
        return s;
    }

    // ---------------------------------------------------------------- ActionScript 3 (ABC)

    /// <summary>Reads one ABC block: the constant pool (strings, namespaces, multinames), then the methods, metadata
    /// and instances, for the class names. What was read before a problem is kept.</summary>
    void Abc(ReadOnlySpan<byte> abc)
    {
        AbcBlocks++;
        var r = new AbcReader(abc.ToArray());
        string[] strings = [""];
        (int Kind, int Name)[] namespaces = [(0, 0)];
        (int Kind, int Ns, int Name)[] multinames = [(0, 0, 0)];
        string stage = "the header";
        try
        {
            r.Skip(4);   // minor, major version
            stage = "the constant pool";
            int n = r.Count();
            for (int i = 1; i < n; i++) r.U30();   // ints (s32, same encoding)
            n = r.Count();
            for (int i = 1; i < n; i++) r.U30();   // uints
            n = r.Count();
            r.Skip(8L * Math.Max(0, n - 1));       // doubles
            n = r.Count();
            strings = new string[Math.Max(1, n)];
            strings[0] = "";
            for (int i = 1; i < n; i++)
            {
                strings[i] = r.Utf8(r.U30());
                if (strings[i] != "") Strings.Add(strings[i]);
            }
            n = r.Count();
            namespaces = new (int, int)[Math.Max(1, n)];
            for (int i = 1; i < n; i++)
            {
                int kind = r.U8(), name = r.Index(strings.Length);
                namespaces[i] = (kind, name);
                if (name > 0 && strings[name] != "") NamespaceStrings.Add(strings[name]);
            }
            n = r.Count();
            for (int i = 1; i < n; i++) { int c = r.Count(); for (int k = 0; k < c; k++) r.U30(); }   // namespace sets
            n = r.Count();
            multinames = new (int, int, int)[Math.Max(1, n)];
            for (int i = 1; i < n; i++)
            {
                int kind = r.U8();
                switch (kind)
                {
                    case 0x07: case 0x0D: { int ns = r.Index(namespaces.Length), name = r.Index(strings.Length); multinames[i] = (kind, ns, name); break; }   // QName
                    case 0x0F: case 0x10: multinames[i] = (kind, 0, r.Index(strings.Length)); break;   // RTQName
                    case 0x11: case 0x12: break;                                                          // RTQNameL
                    case 0x09: case 0x0E: { int name = r.Index(strings.Length); r.U30(); multinames[i] = (kind, 0, name); break; }   // Multiname
                    case 0x1B: case 0x1C: r.U30(); break;                                                 // MultinameL
                    case 0x1D: { r.U30(); int c = r.Count(); for (int k = 0; k < c; k++) r.U30(); break; }   // TypeName (generic Vector.<T>)
                    default: throw new InvalidDataException($"unknown multiname kind 0x{kind:X2}");
                }
            }
            stage = "the methods";
            n = r.Count();
            for (int i = 0; i < n; i++)
            {
                int pc = r.Count();
                r.U30();                                   // return type
                for (int k = 0; k < pc; k++) r.U30();      // parameter types
                r.U30();                                   // name
                int flags = r.U8();
                if ((flags & 0x08) != 0) { int oc = r.Count(); for (int k = 0; k < oc; k++) { r.U30(); r.U8(); } }
                if ((flags & 0x80) != 0) for (int k = 0; k < pc; k++) r.U30();
            }
            stage = "the metadata";
            n = r.Count();
            for (int i = 0; i < n; i++) { r.U30(); int c = r.Count(); for (int k = 0; k < c; k++) { r.U30(); r.U30(); } }
            stage = "the classes";
            n = r.Count();
            for (int i = 0; i < n; i++)
            {
                int name = r.Index(multinames.Length);
                r.U30();                                   // super class
                int flags = r.U8();
                if ((flags & 0x08) != 0) r.U30();          // protected namespace
                int ic = r.Count();
                for (int k = 0; k < ic; k++) r.U30();      // interfaces
                r.U30();                                   // instance initializer
                Traits(r);
                if (ClassName(name, strings, namespaces, multinames) is { } cn) Classes.Add(cn);
            }
        }
        catch (InvalidDataException e)
        {
            Problems.Add($"code block {AbcBlocks}: {stage} couldn't be read ({e.Message}); what came before is kept");
        }
    }

    static string? ClassName(int mn, string[] strings, (int Kind, int Name)[] namespaces, (int Kind, int Ns, int Name)[] multinames)
    {
        var (kind, ns, name) = multinames[mn];
        if (kind is not (0x07 or 0x0D) || name <= 0) return null;
        var pkg = ns > 0 && namespaces[ns].Name > 0 ? strings[namespaces[ns].Name] : "";
        return pkg == "" ? strings[name] : pkg + "." + strings[name];
    }

    static void Traits(AbcReader r)
    {
        int n = r.Count();
        for (int i = 0; i < n; i++)
        {
            r.U30();                                       // name
            int kind = r.U8();
            switch (kind & 0x0F)
            {
                case 0: case 6:                            // slot, const
                    r.U30(); r.U30();
                    if (r.U30() != 0) r.U8();
                    break;
                case 1: case 2: case 3: case 4: case 5:    // method, getter, setter, class, function
                    r.U30(); r.U30();
                    break;
                default: throw new InvalidDataException($"unknown trait kind {kind & 0x0F}");
            }
            if ((kind >> 4 & 0x04) != 0) { int c = r.Count(); for (int k = 0; k < c; k++) r.U30(); }
        }
    }

    /// <summary>Reads the variable-length numbers of an ABC block; every count is checked against the bytes left.</summary>
    sealed class AbcReader(byte[] b)
    {
        int pos;

        public int U8()
        {
            if (pos >= b.Length) throw new InvalidDataException("ends early");
            return b[pos++];
        }

        public uint U30()
        {
            uint v = 0;
            for (int i = 0; i < 5; i++)
            {
                int x = U8();
                v |= (uint)(x & 0x7F) << (7 * i);
                if ((x & 0x80) == 0) break;
            }
            return v;
        }

        /// <summary>A count of entries that each take at least one byte.</summary>
        public int Count()
        {
            var v = U30();
            if (v > b.Length - pos) throw new InvalidDataException($"a count of {v:N0} is more than the bytes left");
            return (int)v;
        }

        /// <summary>An index into a table of this many entries.</summary>
        public int Index(int size)
        {
            var v = U30();
            if (v >= size) throw new InvalidDataException($"an index of {v:N0} is past the end of its table of {size:N0}");
            return (int)v;
        }

        public void Skip(long n)
        {
            if (n > b.Length - pos) throw new InvalidDataException("ends early");
            pos += (int)n;
        }

        public string Utf8(uint n)
        {
            if (n > b.Length - pos) throw new InvalidDataException("a string runs past the end");
            var s = Encoding.UTF8.GetString(b, pos, (int)n);
            pos += (int)n;
            return s;
        }
    }

    // ---------------------------------------------------------------- what it names

    /// <summary>The network names this file holds: (name, kind), kind one of "code name", "web address", "imported file",
    /// "file flag". Sorted, each once.</summary>
    public List<(string Name, string Kind)> NetworkUse()
    {
        var found = new SortedSet<(string, string)>(Comparer<(string, string)>.Create((a, b) => string.CompareOrdinal(a.Item1, b.Item1) is var n && n != 0 ? n : string.CompareOrdinal(a.Item2, b.Item2)));
        foreach (var s in Strings)
        {
            var last = s;
            var cut = s.LastIndexOfAny(['.', ':']);
            if (cut >= 0) last = s[(cut + 1)..];
            if (NetworkNames.Contains(last, StringComparer.Ordinal)) found.Add((last, "code name"));
            if (!NamespaceStrings.Contains(s) && IsUrl(s)) found.Add((s, "web address"));
        }
        foreach (var i in Imports.Where(IsUrl)) found.Add((i, "imported file"));
        if (UseNetworkFlag) found.Add(("UseNetwork", "file flag"));
        return found.ToList();
    }

    public static bool IsUrl(string s) => UrlSchemes.Any(u => s.StartsWith(u, StringComparison.OrdinalIgnoreCase));

    /// <summary>The names by kind, for the compare: class, symbol, imported file, and string (the strings that aren't a
    /// class's own name or a symbol).</summary>
    public Dictionary<string, HashSet<string>> Names()
    {
        var shortClass = new HashSet<string>(Classes.Select(c => c[(c.LastIndexOf('.') + 1)..]), StringComparer.Ordinal);
        return new()
        {
            ["class"] = new(Classes, StringComparer.Ordinal),
            ["symbol"] = new(Symbols, StringComparer.Ordinal),
            ["imported file"] = new(Imports, StringComparer.Ordinal),
            ["string"] = new(Strings.Where(s => !shortClass.Contains(s) && !Classes.Contains(s) && !Symbols.Contains(s) && !Imports.Contains(s)), StringComparer.Ordinal),
        };
    }

    public static readonly string[] NameKinds = ["class", "symbol", "imported file", "string"];
}

/// <summary>0.32.0 code review: a menu file not read only because of the reader's own size limit (not a damaged file) is an
/// InvalidDataException marked in its Data.</summary>
public static class SwfLimit
{
    const string Key = "sf-mod-check.swf-limit";
    public static InvalidDataException Error(string message) { var e = new InvalidDataException(message); e.Data[Key] = true; return e; }
    public static bool Is(Exception e) => e.Data.Contains(Key);
}
