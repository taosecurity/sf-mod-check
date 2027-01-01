// `edit --new-record "<type>=<EditorID>"` (0.43.0): makes a record from nothing, under the plugin's next free FormID. It comes before every other edit:
// the others are made in the plugin with the new records in it (Path and Bytes), so --type and --where find them too.
using Mutagen.Bethesda.Plugins;

namespace SfModCheck;

/// <summary>One `--new-record`: the record's type and its EditorID.</summary>
public sealed record NewRecordName(string Type, string EditorId)
{
    /// <summary>Splits "MESG=MyMod_Hello". Null, with why, when it isn't one.</summary>
    public static NewRecordName? Parse(string text, out string why)
    {
        var at = text.IndexOf('=');
        NewRecordName? name = at < 0 ? null : new(text[..at].Trim().ToUpperInvariant(), text[(at + 1)..].Trim());
        why = name is { Type.Length: 4, EditorId.Length: > 0 } ? "" : $"{NewRecord.Option} needs <type>=<EditorID>, for example {NewRecord.Option} \"MESG=MyMod_Hello\", not \"{SafeText.OneLine(text)}\".";
        return why == "" ? name : null;
    }
}

/// <summary>The plugin with the new records in it, in a file of its own that goes with Dispose.</summary>
sealed class NewRecord : IDisposable
{
    public const string Option = "--new-record";
    /// <summary>Goes when somebody has seen one in the game.</summary>
    public const string NotTried = "Nobody has yet tried a record that sf-mod-check made from nothing in the game: look at it in the game before you share the mod.";

    /// <summary>The plugin with the new records, under the input's file name.</summary>
    public string Path { get; private init; } = "";
    /// <summary>The same file's bytes.</summary>
    public byte[] Bytes { get; private init; } = [];
    /// <summary>One for each new record, each with Made set.</summary>
    public List<EditChange> Changes { get; } = [];
    /// <summary>What the other edits of the run change.</summary>
    public IReadOnlyList<EditChange> Others { get; set; } = [];

    /// <summary>A new record: its number in the plugin, and its bytes.</summary>
    sealed record Made(NewRecordName Name, uint Number, FormKey Key, byte[] Bytes)
    {
        /// <summary>What only the modder knows, and the record doesn't say yet.</summary>
        public IReadOnlyList<Blank> Blanks { get; set; } = BlanksOf(Name.Type, Subrecords.Parse(Bytes.AsSpan(24), out _));
    }
    readonly List<Made> made = [];

    /// <summary>A field that the modder has to fill in.</summary>
    /// <param name="Name">the name that --set takes</param>
    sealed record Blank(string Field, string What, string Name);

    static readonly Dictionary<string, Blank[]> ToFillIn = new()
    {
        ["MESG"] = [new("DESC", "text", "Description")],
        ["COBJ"] = [new("BNAM", "workbench", "WorkbenchKeyword"), new("CNAM", "object that it makes", "CreatedObject")],
        ["MISC"] = [new("MODL", "model", "Model.File")],
    };

    static IReadOnlyList<Blank> BlanksOf(string type, List<(string Type, byte[] Data)> fields) =>
        [.. ToFillIn.GetValueOrDefault(type, []).Where(b => fields.Find(f => f.Type == b.Field).Data is not { } data || data.All(x => x == 0))];

    /// <summary>The types it makes.</summary>
    public static readonly string[] Types = ["MESG", "FLST", "GLOB", "KYWD", "COBJ", "MISC", "LVLI", "LMSW"];

    /// <summary>The fields that every official record of the type has (data\required-fields-seen.txt), in the order they have there. Each holds what nearly every
    /// official record with nothing to say there holds (2671 MESG, 1415 FLST, 3275 GLOB, 6950 KYWD, 3511 COBJ, 1495 MISC and 6541 LVLI were counted). A MISC gets no
    /// model (MODL): all of them have one, and none is empty.</summary>
    /// <param name="swap">an LMSW's block</param>
    static List<(string Type, byte[] Data)> Fields(NewRecordName name, Func<byte[]> swap)
    {
        static byte[] Zeros(int n) => new byte[n];
        var fields = name.Type switch
        {
            "MESG" => [("DESC", Zeros(1)), ("INAM", Zeros(4)), ("DNAM", Zeros(4)), ("BNAM", [0xFF, 0xFF, 0xFF, 0xFF])],
            "FLST" => [("ANAM", Zeros(4))],
            "GLOB" => [("FLTV", Zeros(4))],
            "KYWD" => [("CNAM", [0xFF, 0xFF, 0xFF, 0]), ("TNAM", Zeros(4)), ("FNAM", Zeros(4))],
            // it makes 1 (NNAM); LRNM is 3 in all of them
            "COBJ" => [("DESC", Zeros(1)), ("BNAM", Zeros(4)), ("CNAM", Zeros(4)), ("NNAM", [1, 0]), ("SNAM", Zeros(4)), ("TNAM", Zeros(1)), ("LRNM", [3]), ("DATA", Zeros(4)), ("RECF", Zeros(8))],
            // FLLD is 1 in all of them
            "MISC" => [("OBND", Zeros(24)), ("ODTY", Zeros(4)), ("FLLD", [1, 0, 0, 0]), ("DATA", Zeros(8))],
            "LVLI" => [("OBND", Zeros(24)), ("ODTY", Zeros(4)), ("LVLD", Zeros(4)), ("LVLM", Zeros(1)), ("LVLF", Zeros(2)), ("FLLD", [1, 0, 0, 0])],
            "LMSW" => new List<(string, byte[])> { ("REFL", swap()) },
            _ => throw new EditRefusedException($"{Option} doesn't make a {SafeText.OneLine(name.Type)}: it makes {string.Join(", ", Types[..^1])} and {Types[^1]}.",
                $"For another type, copy a record like the one you want with `sf-mod-check copy <plugin> --record <record> --as-new --prefix <prefix> --into <your plugin> --out <new file>`, then change it with {BulkEdit.Set}."),
        };
        fields.Insert(0, ("EDID", System.Text.Encoding.ASCII.GetBytes(name.EditorId + "\0")));
        return fields;
    }

    /// <summary>The groups of a plugin in the order Starfield.esm has them.</summary>
    const string GroupOrder = "GMST KYWD FFKW LCRT AACT TRNS TXST GLOB DMGT CLAS FACT AFFE HDPT RACE SOUN SECH ASPC AOPF MGEF LTEX PDCL ENCH SPEL ACTI CURV CUR3 ARMO BOOK CONT DOOR LIGH MISC STAT SCOL PKIN MSTT GRAS FLOR FURN WEAP AMMO "
        + "NPC_ LVLN LVLP KEYM ALCH IDLM BMMO PROJ HAZD BNDS TERM LVLI GBFT GBFM LVLB WTHR WTHS CLMT SPGD REGN NAVI CELL WRLD NAVM DIAL INFO QUST IDLE PACK CSTY LSCR ANIO WATR EFSH EXPL DEBR IMGS IMAD FLST PERK BPTD ADDN AVIF CAMS CPTH VTYP "
        + "MATT IPCT IPDS ARMA LCTN MESG DOBJ DFOB LGTM MUSC FSTP FSTS SMBN SMQN SMEN DLBR MUST EQUP SCEN OTFT ARTO MOVT COLL CLFM REVB RFGP AMDL AAMD MAAM LAYR COBJ OMOD ZOOM INNR KSSM AORU STAG IRES BIOM NOCM LENS OVIS STND STMP GCVR MRPH "
        + "TRAV RSGD OSWP ATMO LVSC SPCH AAPD VOLI SFBK SFPC SFPT SFTR PCMT BMOD STBH PNDT CNDF PCBN PCCN STDT WWED RSPJ AOPS AMBS WBAR PTST LMSW FORC TMLM EFSQ SDLT MTPT CLDF FOGV WKMF LGDI PSDC SUNP PMFT TODD AVMD CHAL FXPD";

    /// <summary>Makes the records. Throws EditRefusedException when one can't be made.</summary>
    /// <param name="input">the plugin, which was read from inputPath</param>
    /// <param name="find">a master's file by its name, or null</param>
    /// <param name="folders">where the plugin's masters are, the Data folder last</param>
    public static NewRecord Make(byte[] input, string inputPath, IReadOnlyList<NewRecordName> names, Func<string, string?> find, Func<string, Style?> masterStyle, IReadOnlyList<string> folders)
    {
        var self = SafeText.OneLine(System.IO.Path.GetFileName(inputPath));
        if (OwnTexts.Needed(input))
            throw new EditRefusedException($"{self} is localized: its texts are in string files, which a new record's text can't go into.", "Make the record in a plugin that holds its own texts.");
        var (_, masters, headerSize, records) = PluginEdit.Layout(input);
        MasterList.RefuseUnreadable(self, masters, find, "the new records can't get numbers");
        foreach (var n in names)
            if (n.EditorId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
                throw new EditRefusedException($"{SafeText.OneLine(n.EditorId)} isn't an EditorID: it can have the letters A to Z, digits, _ and -.", $"Give another name, for example {Option} \"{SafeText.OneLine(n.Type)}=MyMod_Hello\".");
        if (names.GroupBy(n => n.EditorId, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twins)
            throw new EditRefusedException($"{twins.Count()} new records would have the EditorID {twins.Key}.", "Give each one its own.");
        foreach (var path in PluginEdit.AllMasters(masters, find).Prepend(inputPath))
            if (names.FirstOrDefault(n => EditorIds.Of(path).Contains(n.EditorId.ToLowerInvariant())) is { } n)
                throw new EditRefusedException($"the EditorID {n.EditorId} is taken: {SafeText.OneLine(System.IO.Path.GetFileName(path))} has a record with that name.", "Give another one.");

        var plugin = new CopyTarget(inputPath, folders, find);
        var ids = plugin.FreeIds().Take(names.Count).ToList();
        if (ids.Count < names.Count)
            throw new EditRefusedException($"{self} is a {FormIdChange.Named(plugin.Style)} plugin with {(ids.Count == 0 ? "no free ID" : RecipeCommand.Count(ids.Count, "free ID"))}, and {(names.Count == 1 ? "the new record needs one" : $"the {names.Count} new records need one each")}.",
                "Make the record in another plugin.");
        byte[]? swap = null;   // one for all new LMSW records: the search goes through a master
        var all = names.Zip(ids.Select(plugin.Own), (n, number) => new Made(n, number, plugin.KeyOf(number), Record(number, n, () => swap ??= EmptySwap(input, records, masters, find, masterStyle)))).ToList();

        var header = plugin.Header(ids.Max());
        byte[] copies = [.. header, .. all.GroupBy(m => m.Name.Type).SelectMany(g => Group(g.Key, g.SelectMany(m => m.Bytes)))];
        byte[] order = [.. new byte[24], .. GroupOrder.Split(' ').SelectMany(type => Group(type, []))];
        var output = CopyMerge.Merge([.. header, .. input.AsSpan(24 + (int)headerSize)], copies, header.Length, plugin.KeyOf, order, new HashSet<FormKey>());
        RecordRemoval.SetCount(output);

        var folder = WorkFolders.New("edit");
        var its = new NewRecord { Path = System.IO.Path.Combine(folder, plugin.Name), Bytes = output };
        its.made.AddRange(all);
        its.Changes.AddRange(all.Select(m => new EditChange(Option[2..], m.Key.ToString(), $"{m.Name.Type} {m.Name.EditorId}") { Made = (m.Name.Type, m.Name.EditorId) }));
        File.WriteAllBytes(its.Path, output);
        return its;
    }

    /// <summary>Where a header has the next free ID. HEDR comes first.</summary>
    const int NextAt = 24 + 6 + 8;

    static byte[] Group(string type, IEnumerable<byte> records)
    {
        byte[] group = [.. "GRUP"u8, .. new byte[4], .. System.Text.Encoding.ASCII.GetBytes(type), .. new byte[12], .. records];
        BitConverter.GetBytes(group.Length).CopyTo(group, 4);
        return group;
    }

    static byte[] Record(uint number, NewRecordName name, Func<byte[]> swap)
    {
        var body = PluginEdit.PackFields(Fields(name, swap));
        byte[] record = [.. System.Text.Encoding.ASCII.GetBytes(name.Type), .. BitConverter.GetBytes(body.Length), .. new byte[4], .. BitConverter.GetBytes(number), .. new byte[4], .. BitConverter.GetBytes(NewCommand.FormVersion), 0, 0, .. body];
        return record;
    }

    /// <summary>A material swap without a swap in it: a block of the plugin or its masters with its lists emptied. It is one with the fewest classes, as
    /// official swaps with nothing in them have.</summary>
    static byte[] EmptySwap(byte[] input, List<RawRecord> records, List<string> masters, Func<string, string?> find, Func<string, Style?> masterStyle)
    {
        (byte[] Block, int Classes)? best = null;
        void Look(byte[] body)
        {
            foreach (var (_, block) in Subrecords.Parse(body, out _).Where(f => ReflectionData.IsReflection(f.Data)))
                if (PackedData.Read(block) is ({ } data, ReflectionObject { IsDiff: false } root) && data.Classes.Count < (best?.Classes ?? int.MaxValue) && root.Members.All(m => m.Value is ReflectionList)
                    && ReflectionWriter.Write(block, data, [root]).AsSpan().SequenceEqual(block))
                    best = (ReflectionWriter.Write(block, data, [root with { Members = [.. root.Members.Select(m => m with { Value = (ReflectionList)m.Value with { ItemTypeId = (uint)ReflectionBuiltInType.None, Items = [] } })] }]), data.Classes.Count);
        }
        foreach (var r in records.Where(r => r.Sig == "LMSW")) Look(PluginEdit.Body(input, r));
        foreach (var master in masters.TakeWhile(_ => best?.Classes != 1))
            PluginEdit.WalkMaster(master, find(master)!, masterStyle, (_, f, r) => { if (r.Sig == "LMSW" && best?.Classes != 1) Look(PluginEdit.Body(f, r)); });
        return best?.Block ?? throw new EditRefusedException("a new LMSW needs the packed data of another one as a pattern, and neither the plugin nor a master has an LMSW.",
            $"Add a plugin that has some as a master first: {MasterList.Add} Starfield.esm.");
    }

    /// <summary>What the report says under the changes, as a NOTE each and in the notes of --json.</summary>
    /// <param name="kept">whether the new file was kept (not so in a preview)</param>
    public IEnumerable<string> Notes(bool kept)
    {
        foreach (var m in made)
        {
            // a preview has no new file to look in, so what --set gives the record counts here too
            var given = Others.Where(c => c.Record == m.Key.ToString() && c.Bulk is { New.Length: > 0 }).Select(c => (c.Bulk!.Value.Field, Value: c.Bulk.Value.New!)).ToList();
            var blanks = m.Blanks.Where(b => given.All(g => g.Field != b.Name)).ToList();
            if (blanks.Count == 0) continue;
            var name = m.Name with { EditorId = given.FindLast(g => g.Field == "EditorID").Value ?? m.Name.EditorId };
            yield return $"{name.Type} {name.EditorId} {(kept ? "has" : "starts with")} {string.Join(" and ", blanks.Select(b => $"no {b.What}"))}, which only you can choose: {string.Join(" and ", blanks.Select(b => $"{BulkEdit.Set} {b.Name}=..."))} with {BulkEdit.Type} {name.Type} {BulkEdit.Where} \"EditorID = {name.EditorId}\".";
        }
        yield return NotTried;
    }

    /// <summary>Tells the diff proof which records are new. A new record that other edits of the run changed is in allow.Changed then, and must come out of it.</summary>
    public DiffAllowance Allow(DiffAllowance allow)
    {
        foreach (var m in made)
        {
            var key = new RecKey("", m.Key.ID);
            allow.Added.Add(key);
            allow.Changed.Remove(key);
        }
        return allow;
    }

    /// <summary>What is wrong with the new records of the new file, or null.</summary>
    /// <param name="file">the new file, under the input's name</param>
    /// <param name="changed">the new records that --set and its like changed after they were made: BulkEdit.Problem looks at those</param>
    public string? Problem(string file, IReadOnlySet<FormKey> changed)
    {
        var plugin = File.ReadAllBytes(file);
        // each new record by its number, with the group it stands in
        var found = new Dictionary<uint, (string Group, byte[] Bytes)>();
        var numbers = made.Select(m => m.Number).ToHashSet();
        using var raw = new RawFile(plugin, file);
        var walker = new RawWalker(raw, deep: false, (_, _, _) => { });
        walker.OnRecord = r =>
        {
            if (numbers.Contains(r.FormId))
                found.TryAdd(r.FormId, (System.Text.Encoding.ASCII.GetString(BitConverter.GetBytes(walker.CurrentGroups.FirstOrDefault().Label)), plugin[(int)r.Offset..((int)r.Offset + 24 + (int)r.Size)]));
        };
        walker.Walk();
        if ((LinkPlaces.U32(plugin, NextAt) & 0xFFFFFF) <= made.Max(m => m.Key.ID)) return "the header's next free ID isn't above those of the new records";
        foreach (var m in made)
        {
            var shown = CopyRecords.Shown(m.Name.Type, m.Name.EditorId, m.Key);
            if (!found.TryGetValue(m.Number, out var its) || its.Group != m.Name.Type) return $"{shown} isn't in the new file's {m.Name.Type} group";
            if (!changed.Contains(m.Key) && !its.Bytes.AsSpan().SequenceEqual(m.Bytes)) return $"{shown} isn't what was made";
            m.Blanks = BlanksOf(m.Name.Type, Subrecords.Parse(its.Bytes.AsSpan(24), out _));
        }
        return null;
    }

    public void Dispose()
    {
        if (Path == "") return;
        var work = System.IO.Path.GetDirectoryName(Path)!;
        try { Directory.Delete(work, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"edit: {work} can't be deleted: {e.Message}"); }
    }
}
