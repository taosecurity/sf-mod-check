// 0.29.0 (PMTW6 step 2): two record layouts that the Creation Kit never writes and that Mutagen 0.54.4 can't read, so
// one bad record used to stop check, summary and triage part way (CANNOT CHECK). Seen together in a real mod:
//   1. a BGSStoredTraversals_Component (BFCB) with no STRD field after it. Mutagen's reader assumes the STRD is there
//      and throws "Nullable object must have a value", which ends the read of the whole record group. Every official
//      copy has one (Starfield.esm 1.16.244.0: 799 of 799; an empty list is an 8-byte STRD with two zero counts).
//   2. interior CELL records (with their child groups) straight in the top-level CELL group, outside any block and
//      sub-block group. Mutagen expects a block group there and throws "Read in data that was not a GRUP".
// Neither is changed on disk. When a plugin has one, Mutagen reads an in-memory copy in which (1) gets the empty
// 8-byte STRD and (2) is wrapped in one block and sub-block group, and the command prints one WARNING per kind naming
// the records. Every other plugin is opened from its path exactly as before. The game's handling of either layout is
// not proven.
using System.Text;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;

namespace SfModCheck;

public static class ReadRepair
{
    const int Hdr = 24;
    static readonly byte[] StoredTraversals = "BGSStoredTraversals_Component"u8.ToArray();
    // The biggest compressed record types, which never hold components: not unpacked by the scan.
    static readonly HashSet<string> NoComponents = new(StringComparer.Ordinal) { "NAVM", "NAVI", "LAND" };

    /// <summary>What the scan found: the records that get an empty STRD, and the stretches of the top-level CELL group
    /// that sit outside a block group.</summary>
    public sealed class Plan
    {
        public readonly List<(string Sig, uint FormId, string? EditorId)> NoStrd = new();
        public readonly HashSet<long> NoStrdOffsets = new();
        public readonly List<(string Sig, uint FormId, string? EditorId)> LooseCells = new();
        public readonly List<(long Start, long End)> LooseRanges = new();
        public long CellGroup = -1;
        public bool Any => NoStrd.Count > 0 || LooseRanges.Count > 0;

        /// <summary>One WARNING text per kind, each naming up to five records.</summary>
        public List<string> Warnings()
        {
            var w = new List<string>();
            if (NoStrd.Count > 0)
                w.Add($"{Count(NoStrd.Count, "record")} ({Names(NoStrd)}) {(NoStrd.Count == 1 ? "has" : "have")} a BGSStoredTraversals_Component with no STRD field, " +
                      "which the Creation Kit always writes (an empty list is an 8-byte STRD); Mutagen can't read that, so sf-mod-check read it as an empty list. " +
                      "The game's handling is not proven");
            if (LooseRanges.Count > 0)
                w.Add($"{Count(LooseCells.Count, "interior cell")} ({Names(LooseCells)}) {(LooseCells.Count == 1 ? "sits" : "sit")} straight in the CELL group, outside any block group, " +
                      "which the Creation Kit always writes; Mutagen can't read that, so sf-mod-check read them as if they were in one. The game's handling is not proven");
            return w;
        }

        static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

        static string Names(List<(string Sig, uint FormId, string? EditorId)> list) =>
            string.Join(", ", list.Take(5).Select(r => SafeText.OneLine($"{r.Sig} {r.FormId:X8}{(string.IsNullOrEmpty(r.EditorId) ? "" : " " + r.EditorId)}")))
            + (list.Count > 5 ? $" and {list.Count - 5} more" : "");
    }

    /// <summary>Opens a plugin as Mutagen reads it. When the scan finds one of the two layouts above, Mutagen reads a
    /// repaired copy in memory and warnings lists what was read differently; otherwise it is opened from its path as
    /// before and warnings is empty.</summary>
    public static IStarfieldModDisposableGetter Open(string path, BinaryReadParameters param, out List<string> warnings)
    {
        var key = ModKey.FromFileName(Path.GetFileName(path));
        warnings = new();
        param = DataFolder.ReadParams(path, param);   // 0.33.0: a mirror copy's text comes from its Data folder
        Plan? plan = null;
        try { plan = Scan(path); }
        catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"read repair: {path}: scan stopped ({e.GetType().Name}: {e.Message}); opened as it is"); }
        if (plan is not { Any: true })
            return StarfieldMod.CreateFromBinaryOverlay(new ModPath(key, path), StarfieldRelease.Starfield, param);
        var bytes = Apply(path, plan);
        warnings = plan.Warnings();
        foreach (var w in warnings) Log.Write($"read repair: {key.FileName}: {w}");
        // Read from memory, Mutagen doesn't know the plugin's folder: point its string tables and archives there.
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var read = new BinaryReadParameters
        {
            MasterFlagsLookup = param.MasterFlagsLookup,
            StringsParam = param.StringsParam ?? new StringsReadParameters { StringsFolderOverride = Path.Combine(dir, "Strings"), BsaFolderOverride = dir },
        };
        return StarfieldMod.CreateFromBinaryOverlay(new MemoryStream(bytes, writable: false), StarfieldRelease.Starfield, key, read);
    }

    /// <summary>Finds the two layouts. Null when the file isn't laid out as groups the scan can follow (the normal read
    /// then reports what is wrong) or is too big to copy into memory.</summary>
    public static Plan? Scan(string path)
    {
        using var f = new RawFile(path);
        if (f.Length < Hdr || f.Length > int.MaxValue - 4096 || f.Sig(0) != "TES4") return null;
        var plan = new Plan();
        long pos = Hdr + (long)f.U32(4);
        while (pos < f.Length)
        {
            if (pos + Hdr > f.Length || f.Sig(pos) != "GRUP") return null;
            long size = f.U32(pos + 4);
            if (size < Hdr || pos + size > f.Length) return null;
            var label = f.Sig(pos + 8);
            if (label == "CELL" && f.I32(pos + 12) == 0)
            {
                plan.CellGroup = pos;
                if (!Loose(f, pos + Hdr, pos + size, plan)) return null;
            }
            if (!Records(f, pos + Hdr, pos + size, plan)) return null;
            pos += size;
        }
        return plan;
    }

    // The top CELL group's direct children. Mutagen reads any group there as a block (it doesn't check the group type:
    // plugins it wrote with no GroupType set have type 0 there and read fine), so only a record is loose: a run starts
    // at a record and takes the cell child groups (type 6) right after it; any other group ends it.
    static bool Loose(RawFile f, long pos, long end, Plan plan)
    {
        long runStart = -1;
        while (pos < end)
        {
            if (pos + Hdr > end) return false;
            var sig = f.Sig(pos);
            long size = sig == "GRUP" ? f.U32(pos + 4) : Hdr + (long)f.U32(pos + 4);
            if ((sig == "GRUP" && size < Hdr) || pos + size > end) return false;
            if (sig != "GRUP")
            {
                if (runStart < 0) runStart = pos;
                plan.LooseCells.Add((sig, f.U32(pos + 12), EditorId(f, pos)));
            }
            else if (runStart >= 0 && f.I32(pos + 12) != 6)
            {
                plan.LooseRanges.Add((runStart, pos));
                runStart = -1;
            }
            pos += size;
        }
        if (runStart >= 0) plan.LooseRanges.Add((runStart, end));
        return true;
    }

    // Every record in [pos, end): marks a stored-traversals component with no STRD.
    static bool Records(RawFile f, long pos, long end, Plan plan)
    {
        while (pos < end)
        {
            if (pos + Hdr > end) return false;
            var sig = f.Sig(pos);
            if (sig == "GRUP")
            {
                long gsize = f.U32(pos + 4);
                if (gsize < Hdr || pos + gsize > end) return false;
                if (!Records(f, pos + Hdr, pos + gsize, plan)) return false;
                pos += gsize;
                continue;
            }
            long size = f.U32(pos + 4);
            if (pos + Hdr + size > end) return false;
            // an uncompressed body is searched in place; only a hit (or a compressed body) is copied
            var compressed = (f.U32(pos + 8) & Flags.Compressed) != 0;
            if (!NoComponents.Contains(sig) && (compressed || f.Span(pos + Hdr, (int)size).IndexOf(StoredTraversals) >= 0)
                && Body(f, pos) is { } body && body.AsSpan().IndexOf(StoredTraversals) >= 0 && InsertAt(body).Count > 0)
            {
                plan.NoStrd.Add((sig, f.U32(pos + 12), EditorIdOf(body)));
                plan.NoStrdOffsets.Add(pos);
            }
            pos += Hdr + size;
        }
        return true;
    }

    // The record's body, unpacked when it is compressed; null when it doesn't unpack.
    static byte[]? Body(RawFile f, long pos)
    {
        var size = (int)f.U32(pos + 4);
        var stored = f.Span(pos + Hdr, size);
        return (f.U32(pos + 8) & Flags.Compressed) != 0 ? Subrecords.Decompress(stored, out _) : stored.ToArray();
    }

    // Offsets in body just after each stored-traversals BFCB whose next field isn't STRD (or an XXXX before one).
    static List<int> InsertAt(byte[] body)
    {
        var at = new List<int>();
        int i = 0;
        uint? big = null;
        int pending = -1;
        while (i + 6 <= body.Length)
        {
            var type = Encoding.Latin1.GetString(body, i, 4);
            long size = BitConverter.ToUInt16(body, i + 4);
            if (type == "XXXX")
            {
                if (size != 4 || i + 10 > body.Length) break;
                big = BitConverter.ToUInt32(body, i + 6);
                pending = -1;   // an XXXX only ever comes before a large field: the STRD is there
                i += 10;
                continue;
            }
            if (big != null) { size = big.Value; big = null; }
            if (i + 6 + size > body.Length) break;
            if (pending >= 0 && type != "STRD") at.Add(pending);
            pending = -1;
            if (type == "BFCB" && body.AsSpan(i + 6, (int)size).TrimEnd((byte)0).SequenceEqual(StoredTraversals)) pending = i + 6 + (int)size;
            i += 6 + (int)size;
        }
        if (pending >= 0) at.Add(pending);
        return at;
    }

    static string? EditorIdOf(byte[] body)
    {
        if (body.Length < 6 || Encoding.Latin1.GetString(body, 0, 4) != "EDID") return null;
        int n = BitConverter.ToUInt16(body, 4);
        if (6 + n > body.Length) return null;
        return Encoding.UTF8.GetString(body, 6, n).TrimEnd('\0');
    }

    static string? EditorId(RawFile f, long pos)
    {
        try { return Body(f, pos) is { } b ? EditorIdOf(b) : null; }
        catch (Exception e) when (Fatal.Recoverable(e)) { return null; }
    }

    /// <summary>The repaired copy: the same bytes, with an empty STRD after each marked BFCB (the record stored
    /// uncompressed) and the loose cells moved into one block and sub-block group at the end of the CELL group. Every
    /// group size on the way is written again.</summary>
    public static byte[] Apply(string path, Plan plan)
    {
        using var f = new RawFile(path);
        var o = new MemoryStream((int)Math.Min(f.Length + 4096, int.MaxValue));
        long tes4 = Hdr + (long)f.U32(4);
        o.Write(f.Span(0, (int)tes4));
        long pos = tes4;
        while (pos < f.Length)
        {
            long size = f.U32(pos + 4);
            Group(f, o, pos, plan);
            pos += size;
        }
        return o.ToArray();
    }

    static void Group(RawFile f, MemoryStream o, long pos, Plan plan)
    {
        long size = f.U32(pos + 4);
        var start = o.Position;
        o.Write(f.Span(pos, Hdr));
        if (pos == plan.CellGroup && plan.LooseRanges.Count > 0)
        {
            long p = pos + Hdr;
            foreach (var (s, e) in plan.LooseRanges)
            {
                Children(f, o, p, s, plan);
                p = e;
            }
            Children(f, o, p, pos + size, plan);
            // the loose cells, wrapped as block 0, sub-block 0 (Mutagen doesn't check the numbers)
            var block = o.Position;
            o.Write(GroupHeader(2));
            var sub = o.Position;
            o.Write(GroupHeader(3));
            foreach (var (s, e) in plan.LooseRanges) Children(f, o, s, e, plan);
            Size(o, sub);
            Size(o, block);
        }
        else Children(f, o, pos + Hdr, pos + size, plan);
        Size(o, start);
    }

    static void Children(RawFile f, MemoryStream o, long pos, long end, Plan plan)
    {
        while (pos < end)
        {
            if (f.Sig(pos) == "GRUP")
            {
                Group(f, o, pos, plan);
                pos += f.U32(pos + 4);
                continue;
            }
            long size = f.U32(pos + 4);
            if (plan.NoStrdOffsets.Contains(pos) && Body(f, pos) is { } body)
            {
                var ms = new MemoryStream(body.Length + 64);
                int last = 0;
                foreach (var at in InsertAt(body))
                {
                    ms.Write(body, last, at - last);
                    ms.Write("STRD"u8);
                    ms.Write(BitConverter.GetBytes((ushort)8));
                    ms.Write(new byte[8]);   // no traversals, no activator traversals
                    last = at;
                }
                ms.Write(body, last, body.Length - last);
                var header = f.Span(pos, Hdr).ToArray();
                BitConverter.TryWriteBytes(header.AsSpan(4), (uint)ms.Length);
                BitConverter.TryWriteBytes(header.AsSpan(8), BitConverter.ToUInt32(header, 8) & ~Flags.Compressed);
                o.Write(header);
                o.Write(ms.GetBuffer(), 0, (int)ms.Length);
            }
            else o.Write(f.Span(pos, (int)(Hdr + size)));
            pos += Hdr + size;
        }
    }

    static byte[] GroupHeader(int type)
    {
        var h = new byte[Hdr];
        "GRUP"u8.CopyTo(h);
        BitConverter.TryWriteBytes(h.AsSpan(12), type);   // label (8..11) stays 0: block 0, sub-block 0
        return h;
    }

    static void Size(MemoryStream o, long start)
    {
        var end = o.Position;
        o.Position = start + 4;
        o.Write(BitConverter.GetBytes((uint)(end - start)));
        o.Position = end;
    }
}
