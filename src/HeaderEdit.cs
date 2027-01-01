// `edit --clear-light`, `--set-esm`, `--clear-esm`, `--set-author` and `--set-description` (0.43.0): the plugin's own header.
// --clear-light also changes how the plugin's own FormIDs are written, as --clear-medium does, so it goes through RemasteredPlugin (PlanFull).
// Nobody knows whether the game treats an .esm file without the master flag as a master (looked for in the Creation Kit's documents, the game's
// own plugins and 360 installed ones, which all have the flag). So --clear-esm keeps the ONAM list, and says so.
namespace SfModCheck;

sealed class HeaderEdit
{
    public const string ClearLight = "--clear-light", SetEsm = "--set-esm", ClearEsm = "--clear-esm", SetAuthor = "--set-author", SetDescription = "--set-description";
    const string AuthorField = "CNAM", DescriptionField = "SNAM";

    public List<EditChange> Changes { get; } = [];
    /// <summary>Each is a WARNING.</summary>
    public List<string> Warnings { get; } = [];

    /// <summary>The master flag of the new file, or null when it stays as it is, and the header with the list that goes with it.</summary>
    bool? master;
    OnamList? onam;
    /// <summary>The new bytes of the header's texts, by field; null takes the field out.</summary>
    readonly Dictionary<string, byte[]?> texts = [];

    /// <summary>What the options change, or null when the run has none of them. Throws EditRefusedException when one can't be made.</summary>
    /// <param name="header">the plugin's header record</param>
    /// <param name="records">the plugin's records that stay</param>
    /// <param name="find">a master's file by its name, or null</param>
    public static HeaderEdit? Plan(EditPlan plan, byte[] header, List<RawRecord> records, IdMap ids, List<string> masters, Func<string, string?> find)
    {
        if (!plan.SetEsm && !plan.ClearEsm && plan.Author == null && plan.Description == null) return null;
        var edit = new HeaderEdit();
        var self = SafeText.OneLine(ids.Self);
        if (plan.SetEsm || plan.ClearEsm)
        {
            var option = plan.SetEsm ? SetEsm : ClearEsm;
            if ((LinkPlaces.U32(header, 8) & Flags.Master) != 0 == plan.SetEsm)
                throw new EditRefusedException($"{self} {(plan.SetEsm ? "has the master flag already" : "has no master flag")}.", $"Leave out {option}.");
            edit.master = plan.SetEsm;
            edit.onam = OnamList.Write(header, records, ids, masters, find, keepOrder: true);
            edit.Changes.Add(new(option[2..], null, $"the master flag is {(plan.SetEsm ? "set" : "cleared")}; {edit.onam.Change.What}"));
            if (plan.ClearEsm)
                edit.Warnings.Add("all of the game's own plugins have the master flag, and nobody has tested for sf-mod-check how the game loads a plugin without it, be it an .esm or an .esp file, or a plugin that has such a file as a master. Look at the mod in the game before you share it."
                    + (edit.onam.Count == 0 ? "" : $" The header's ONAM list stays, because the game may still treat the file as a master, and then it ignores changes to a master's temporary references that aren't in that list."));
        }
        edit.SetTexts(plan.Bulk?.Only != null ? null : header, plan, self);   // Only: the plugin is the copy that --as-overrides made
        return edit;
    }

    /// <summary>The texts that --as-overrides gives the new plugin, for a preview, which makes none.</summary>
    public static HeaderEdit OfNewPlugin(EditPlan plan)
    {
        var edit = new HeaderEdit();
        edit.SetTexts(null, plan, "");
        return edit;
    }

    /// <summary>Plans the two texts.</summary>
    /// <param name="header">the plugin's header record, or null for the new plugin of --as-overrides, which has no texts of the mod's yet</param>
    void SetTexts(byte[]? header, EditPlan plan, string self)
    {
        if (plan.Author is { } author)
        {
            RefusePatchAuthor(author);
            if (SetText(header, AuthorField, SetAuthor, "author", author, self) == PatchCommand.PatchAuthor)
                Warnings.Add($"{self} is a patch that `sf-mod-check patch` made, which it knows by the author. With another author it counts as any other mod: patch doesn't replace it with a newer one.");
        }
        if (plan.Description is { } text) SetText(header, DescriptionField, SetDescription, "description", text, self);
    }

    /// <summary>Plans one of the two texts, and returns the one the plugin has.</summary>
    /// <param name="what">what the messages call it</param>
    string SetText(byte[]? header, string field, string option, string what, string text, string self)
    {
        var data = header == null ? [] : Subrecords.Parse(header.AsSpan(24), out _).Find(f => f.Type == field).Data ?? [];
        var old = ForbiddenText.Decode(data).TrimEnd('\0');
        // the bytes are compared: a text that is stored in another encoding reads the same here
        if (TextImport.Stored(text, out var windows) is var bytes && header != null && bytes.AsSpan().TrimEnd((byte)0).SequenceEqual(data.AsSpan().TrimEnd((byte)0)))
            throw new EditRefusedException($"{self}'s {what} is {(text == "" ? "empty" : TextImport.Quoted(text))} already.", $"Leave out {option}.");
        // every official plugin has an author field; a description can be missing
        texts[field] = text == "" && field == DescriptionField ? null : Stored(text, what, Warnings);
        Changes.Add(new(option[2..], null, header == null ? $"{what}: {(text == "" ? "none" : TextImport.Quoted(text))}"
            : text == old ? $"{what}: {TextImport.Quoted(text)}, the same text, is stored in {(windows ? "Windows-1252" : "UTF-8")} now"
            : $"{what}: {(old == "" ? "none" : TextImport.Quoted(old))} -> {(text == "" ? "none" : TextImport.Quoted(text))}"));
        return old;
    }

    /// <summary>A text as the header stores it. Adds a warning when that isn't Windows-1252.</summary>
    /// <param name="what">what the message calls it</param>
    internal static byte[] Stored(string text, string what, List<string> warnings)
    {
        var bytes = TextImport.Stored(text, out var windows);
        if (!windows) warnings.Add($"the {what} is stored as UTF-8, because it has letters that Windows-1252, which the Creation Kit uses, doesn't have. Another program may show them wrongly.");
        return bytes;
    }

    /// <summary>`patch` replaces a plugin with its own author, so nobody else's gets that one.</summary>
    internal static void RefusePatchAuthor(string author)
    {
        if (author == PatchCommand.PatchAuthor)
            throw new EditRefusedException($"{PatchCommand.PatchAuthor} is the author that `sf-mod-check patch` gives its own patches, and it replaces a plugin with that author.", "Give another name.");
    }

    /// <summary>--clear-light: the plugin as a full one, with its own numbers in the full form. Throws EditRefusedException when it can't be one.</summary>
    /// <param name="style">the type it has</param>
    public static RemasteredPlugin PlanFull(string inputPath, Style style, List<string> masters, Func<string, string?> find, IReadOnlyList<string> folders)
    {
        if (RawHeader.Read(inputPath) is { } h && (h.Flags & (Flags.Light | Flags.Medium)) == (Flags.Light | Flags.Medium))
            throw new EditRefusedException($"{SafeText.OneLine(Path.GetFileName(inputPath))} has the light flag and the medium flag, so without the light one it is a medium plugin and not a full one.",
                "In the Creation Kit, File > Convert Active File to... makes it a full master.");
        return FormIdChange.PlanFull(inputPath, style, masters, find, folders, Style.Light);
    }

    /// <summary>What the report says of --clear-light.</summary>
    public static EditChange ChangeToFull(RemasteredPlugin plugin) => FormIdChange.ChangeToFull(plugin);

    /// <summary>The change of type as the diff words it.</summary>
    public static readonly string TypeFromLight = FormIdChange.TypeChange(Style.Full, Style.Light);

    /// <summary>The new file's header with these changes: the last step, after every other edit made its own.</summary>
    /// <param name="header">the header record as the other edits leave it; no edit that goes with --set-esm or --clear-esm changes more than its flags</param>
    public byte[] Header(byte[] header)
    {
        var fields = Subrecords.Parse((onam?.Header ?? header).AsSpan(24), out _);
        foreach (var (type, data) in texts)
        {
            fields.RemoveAll(f => f.Type == type);
            // the author comes after HEDR, and the description after the author
            if (data != null) fields.Insert(fields.FindLastIndex(f => f.Type == "HEDR" || f.Type == AuthorField) + 1, (type, data));
        }
        var made = Clean.PackHeader(header, fields);
        if (master is { } on) BitConverter.GetBytes(LinkPlaces.U32(header, 8) & ~Flags.Master | (on ? Flags.Master : 0)).CopyTo(made, 8);
        return made;
    }

    /// <summary>Tells the diff proof what changes: allow.MasterFlag, allow.HeaderTexts, allow.OnamAdded and allow.OnamRemoved.</summary>
    public DiffAllowance Allow(DiffAllowance allow)
    {
        allow.MasterFlag = master;
        foreach (var (type, data) in texts) allow.HeaderTexts[type] = data;
        return onam?.Allow(allow) ?? allow;
    }
}
