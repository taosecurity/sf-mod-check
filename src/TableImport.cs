// `edit --import-table <file>` (0.43.0): gives records the values of a table that `find --type <type> --fields <fields> --export <table>` wrote, after it was changed in a spreadsheet.
// A cell counts as changed when it is another text than `find` writes for the record now, and isn't the same value in the words of a spreadsheet (Same).
// A text goes in as the cell has it: --export writes line breaks and tabs as they are, and a \n in a cell is a backslash and an n, as in a path.
// The value of a changed cell goes the way of --set, so what --set refuses is refused here too. Every row is checked before anything is written.
using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

sealed class TableImport
{
    public const string Option = "--import-table";
    /// <summary>The columns that every table of `find` has. Key chooses the record, and the others are only checked.</summary>
    const string Key = "FormKey", EditorId = "EditorID", Name = "Name", Type = "Type", Winner = "Winner", OwnField = " (field)";
    static readonly string[] Fixed = [Key, EditorId, Name, Type, Winner];

    readonly string shown;
    readonly List<TextTable.Line> rows;
    readonly Dictionary<string, int> places = [];
    readonly List<(FindWhere.Filter Field, int At)> columns = [];
    readonly Dictionary<FormKey, TextTable.Line> byKey = [];
    /// <summary>The changed cells of each column that has one.</summary>
    readonly List<(string Field, Dictionary<FormKey, (int Line, string Text)> Cells)> changed = [];
    /// <summary>The columns that hold links.</summary>
    readonly HashSet<string> links = [];
    int leftOut, cut;

    const string Saved = "In a spreadsheet, save it as \"CSV UTF-8\" or \"Unicode Text\".";

    TableImport(string shown, List<TextTable.Line> rows) => (this.shown, this.rows) = (shown, rows);

    EditRefusedException Wrong(int line, string why, string fix) => new($"Line {line} of {shown}: {why}.", $"{fix} Nothing was changed.");

    /// <summary>Reads the table and checks its columns. Throws EditRefusedException when it isn't one of `find`, or has a column that this type has no field for.</summary>
    public static TableImport Read(string file, string sig)
    {
        var make = $"Write one with `sf-mod-check find --plugin <plugin> {BulkEdit.Type} {sig} --fields <fields> --export <new table>`.";
        var (names, rows) = TextTable.Lines(file, [Key], "a table of records", make);
        var table = new TableImport(SafeText.OneLine(file), rows);
        for (int i = 0; i < names.Count; i++)
        {
            var name = names[i];
            if (name == "" && rows.All(r => r.Cells.Count <= i || r.Cells[i] == "")) continue;   // a spreadsheet can add empty ones
            if (names.Take(i).Contains(name, StringComparer.OrdinalIgnoreCase)) throw new EditRefusedException($"{table.shown} has two columns \"{SafeText.OneLine(name)}\".", "Take one of them out.");
            if (Fixed.FirstOrDefault(f => f.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } known) { table.places[known] = i; continue; }
            // `find` gives a field that addition when a fixed column has its name and another value
            var own = name.EndsWith(OwnField, StringComparison.Ordinal) ? name[..^OwnField.Length] : name;
            if (FindWhere.ParseFields([own is Type or Winner ? own : name], out _) is not [var field])
                throw new EditRefusedException($"{table.shown} has a column \"{SafeText.OneLine(name)}\", which isn't the name of a field.", "Take that column out, or write the table again. " + make);
            if (FindWhere.Check(sig, [field], "--fields") is { } why) throw new EditRefusedException($"{table.shown}: {why}.", "Take that column out, or write the table again with the right type. " + make);
            table.columns.Add((field, i));
        }
        if (table.columns.Count == 0) throw new EditRefusedException($"{table.shown} has no column with a field's values: {string.Join(", ", Fixed)} only say which record a row is for.", make);
        if (rows.Count == 0) throw new EditRefusedException($"{table.shown} has no row with a record.", make);
        foreach (var r in rows)
        {
            var key = table.At(r, Key).Trim();
            if (!FormKey.TryFactory(key, out var its)) throw table.Wrong(r.Number, $"\"{SafeText.OneLine(key)}\" in its {Key} column names no record", $"A {Key} looks like 000800:MyMod.esm, as `find` writes it.");
            if (!table.byKey.TryAdd(its, r)) throw table.Wrong(r.Number, $"{SafeText.OneLine(key)} has a row already, line {table.byKey[its].Number}", "Keep one row for each record.");
        }
        return table;
    }

    static string At(TextTable.Line row, int column) => column < row.Cells.Count ? row.Cells[column] : "";
    string At(TextTable.Line row, string column) => places.TryGetValue(column, out var i) ? At(row, i) : "";

    /// <summary>The records that have a changed cell.</summary>
    public IReadOnlyCollection<FormKey> Chosen => changed.SelectMany(c => c.Cells.Keys).ToHashSet();
    /// <summary>How many rows have none.</summary>
    public int Unchanged => byKey.Count - leftOut - Chosen.Count;

    /// <summary>Compares every row with its record. Throws EditRefusedException at the first wrong one.</summary>
    /// <param name="found">the records that `find` lists for the plugin, the type and the filters</param>
    /// <param name="held">every record of the type that the plugin holds</param>
    public void Compare(FindWhere.Found found, IReadOnlySet<FormKey> held, string self, string sig)
    {
        string Link(IFormLinkGetter l) => found.LinkEid(l) is { } e ? $"{SafeText.OneLine(e)} [{l.FormKey}]" : $"[{l.FormKey}]";
        var hits = found.Hits.ToDictionary(h => h.Key);
        foreach (var (key, row) in byKey)
        {
            if (!hits.TryGetValue(key, out var hit))
            {
                if (!held.Contains(key)) throw Wrong(row.Number, $"{SafeText.OneLine(self)} holds no {sig} {SafeText.OneLine(key.ToString())}", $"Take the row out. {Option} changes only records that the plugin itself holds.");
                leftOut++;
                continue;
            }
            void Fits(string column, string? its, string fix)
            {
                if (places.ContainsKey(column) && At(row, column) is var cell && !SameText(cell, its ?? ""))
                    throw Wrong(row.Number, $"its {column} is \"{SafeText.OneLine(cell)}\", and {key}'s is \"{SafeText.OneLine(its)}\"", fix);
            }
            Fits(EditorId, First(hit.Copies, r => r.EditorID), $"A table doesn't change an {EditorId}: put the old one back, or write the table again.");
            Fits(Type, sig, "Write the table again for this type.");
            Fits(Winner, hit.Winner.Plugin.FileName, $"The row has the values of another plugin's copy of the record: write the table again with `find --plugin` and this plugin.");
            Fits(Name, First(hit.Copies, FindCommand.NameOf), $"A table doesn't change a {Name}: put the old one back, and change it with {BulkEdit.Set} \"{Name}=<text>\".");
            foreach (var (field, at) in columns)
            {
                var cell = At(row, at);
                var values = FindWhere.Values(field, hit.Copies);
                if (values is [IFormLinkGetter] || typeof(IFormLinkGetter).IsAssignableFrom(field.Declared)) links.Add(field.Field);
                var own = values == null ? "" : string.Join("; ", FindWhere.ExportTexts(values, Link, table: true));
                if (SameText(cell, own) || Same(cell, values)) continue;
                var now = SafeText.OneLine(own);
                string What() => $"{field.Field} of {SafeText.OneLine(First(hit.Copies, r => r.EditorID) ?? "")} [{key}]";
                if (cell.Trim() == "") throw Wrong(row.Number, $"{What()} is empty, and the record has \"{now}\"", $"{Option} takes no value out: put it back, and use {ListRows.Clear} \"{field.Field}\".");
                if (Lost(cell, own) || Lost(cell, now)) throw Wrong(row.Number, $"{What()} has a letter that was lost when the table was written", $"Write the table again with `find --export`, which keeps every letter. {Saved} If you changed the letter yourself, do it with {BulkEdit.Set}.");
                if (Garbled(cell, own) || Garbled(cell, now)) throw Wrong(row.Number, $"{What()} is \"{SafeText.OneLine(cell)}\", which is \"{now}\" read in the wrong encoding", $"Write the table again with `find --export`, which keeps every letter. {Saved}");
                if (now != own && SafeText.OneLine(cell) == cell && Escape.Match(cell) is { Success: true } escape) throw Wrong(row.Number, $"{What()} has {escape.Value}, and the record's text has line breaks, tabs or other signs that `find --tsv` writes that way", "Write the table with `find --export`, which has them as they are, and change the text there. A text of one line that is to have a backslash there goes in with " + BulkEdit.Set + ".");
                var cells = changed.Find(c => c.Field == field.Field).Cells;
                if (cells == null) changed.Add((field.Field, cells = []));
                cells[key] = (row.Number, ValueOf(cell, field, values, own));
            }
        }
        Log.Write($"edit: import-table: {byKey.Count} rows, {columns.Count} fields, {Chosen.Count} records to change, {leftOut} left out by the filters, {cut} numbers cut short");
        if (changed.Count == 0)
            throw new EditRefusedException($"{shown} has nothing to change: {(leftOut == byKey.Count ? $"no row of it is for a record that {BulkEdit.Where} chooses" : $"every value in it is the one that {SafeText.OneLine(self)} holds")}.",
                string.Join(" ", [.. Notes, "Change a cell in it, save it and run this again."]));
    }

    /// <summary>What the report says under the changes.</summary>
    public IEnumerable<string> Notes
    {
        get
        {
            if (leftOut > 0) yield return $"{FormIdChange.Many(leftOut)} row{(leftOut == 1 ? " of the table is" : "s of the table are")} for {(leftOut == 1 ? "a record" : "records")} that {BulkEdit.Where} doesn't choose, and {(leftOut == 1 ? "was" : "were")} left out.";
            if (cut > 0) yield return $"{FormIdChange.Many(cut)} number{(cut == 1 ? " in the table has" : "s in the table have")} fewer digits than the record's, as a spreadsheet shows a long one. {(cut == 1 ? "It counts" : "They count")} as unchanged.";
        }
    }

    /// <summary>What the winning copy of a record has; a partial form without it keeps the earlier copy's, as in `find`.</summary>
    static string? First(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies, Func<IMajorRecordGetter, string?> of)
    {
        for (int i = copies.Count - 1; i >= 0; i--)
            if (of(copies[i].Rec) is { Length: > 0 } text) return text;
            else if (!FieldCompare.IsPartial(copies[i].Rec)) break;
        return null;
    }

    // ---- is a cell what the record holds?

    /// <summary>Whether a cell is the text that `find` writes, with --export or --tsv, with or without the ' before a text like a formula. A spreadsheet can save line breaks
    /// of another kind, and when it opens a table of --tsv it takes the quote marks of a text that begins with one.</summary>
    static bool SameText(string cell, string own)
    {
        if (cell == own) return true;
        var (now, text) = (SafeText.OneLine(own), TextImport.Lines(cell));
        return new[] { TextImport.Lines(own), TextImport.Lines(FindWhere.ExportCell(own)), now, FindWhere.ExportCell(now) }.Contains(text) || now.StartsWith('"') && cell == WithoutQuotes(now);
    }

    static string WithoutQuotes(string text)
    {
        var all = new StringBuilder();
        int i = 1;
        for (; i < text.Length; i++)
            if (text[i] != '"') all.Append(text[i]);
            else if (i + 1 < text.Length && text[i + 1] == '"') all.Append(text[i++]);
            else break;
        return all.Append(i < text.Length ? text[(i + 1)..] : "").ToString();
    }

    /// <summary>Whether a cell is the one value that the record holds in other words: TRUE, 12.50%, or a number with fewer digits.</summary>
    bool Same(string cell, List<object?>? values)
    {
        var its = (values ?? []).SelectMany(v => FindWhere.IsList(v) ? ((IEnumerable)v!).Cast<object?>() : [v]).ToList();
        if (its is not [{ } held] || cell.Trim() == "" || held is string or ITranslatedStringGetter) return false;
        if (held is IFormLinkGetter link) return Record.Match(cell) is { Success: true, Groups: var g } && g["name"].Length == 0 && FormKey.TryFactory(g["key"].Value, out var key) && key == link.FormKey;
        if (FieldSet.Parse(held.GetType(), Whole(cell, held.GetType()), held) is { } value && FieldSet.Same(held, value)) return true;
        if (!CutShort(cell.Trim(), BulkEdit.Plain(held))) return false;
        cut++;
        return true;
    }

    /// <summary>A whole number as its field takes it: 5 for 5.0. Any other cell as it is.</summary>
    static string Whole(string cell, Type type) => ValueMath.IsWhole(type) && ValueMath.Exact(cell) is { } n && n == decimal.Truncate(n) ? n.ToString("0", CultureInfo.InvariantCulture) : cell;

    static readonly Regex Number = new(@"^-?(?<whole>\d+)(?:\.(?<part>\d+))?(?:[Ee](?<e>[+-]?\d{1,3}))?\z", RegexOptions.CultureInvariant);

    /// <summary>A number with an exponent as `find` writes it, such as 1.1920929E-07, and as Excel shows and saves it: 1.19E-07.</summary>
    static readonly Regex Exponent = new(@"^-?[0-9](?:\.[0-9]+)?E[+-][0-9]{2,3}\z", RegexOptions.CultureInvariant), ThreeDigits = new(@"^-?[0-9]\.[0-9]{2}[Ee][+-][0-9]{2,3}\z", RegexOptions.CultureInvariant);

    /// <summary>Whether a number is the record's with fewer digits, which is only so when a spreadsheet can't show all of the record's. Excel shows at most 11 places of one
    /// and saves what it shows; six digits or more are left then. Of a share it shows two decimals, and of a number with an exponent three digits.</summary>
    static bool CutShort(string cell, string now)
    {
        if (now.EndsWith('%')) return Regex.IsMatch(cell, @"^\d+\.\d\d%\z")
            && decimal.TryParse(cell[..^1], CultureInfo.InvariantCulture, out var share) && share == decimal.Round(decimal.Parse(now[..^1], CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero);
        if (ThreeDigits.IsMatch(cell) && Exponent.IsMatch(now))
        {
            var ((of, e), (its, power)) = (Parts(cell), Parts(now));
            its = decimal.Round(its, 2, MidpointRounding.AwayFromZero);
            return (of, e) == (Math.Abs(its) < 10 ? (its, power) : (its / 10, power + 1));   // 9.999E-08 is 1.00E-07
        }
        if (now.TrimStart('-').Length <= 11 || Number.Match(cell) is not { Success: true } a || !Number.IsMatch(now)) return false;
        var digits = (a.Groups["whole"].Value + a.Groups["part"].Value).TrimStart('0').Length;
        if (digits < 6 || !double.TryParse(cell, CultureInfo.InvariantCulture, out var x) || double.IsInfinity(x)) return false;
        var y = double.Parse(now, CultureInfo.InvariantCulture);
        var step = Math.Pow(10, (a.Groups["e"].Success ? int.Parse(a.Groups["e"].Value, CultureInfo.InvariantCulture) : 0) - a.Groups["part"].Length);
        return Math.Abs(x - y) <= step * 0.5000001;

        static (decimal, int) Parts(string number) => number.Split('E', 'e') is [var digits, var e] ? (decimal.Parse(digits, CultureInfo.InvariantCulture), int.Parse(e, CultureInfo.InvariantCulture)) : default;
    }

    /// <summary>The encodings that a program may take UTF-8 for: those of Windows and its console.</summary>
    static readonly Encoding[] Others = [.. new[] { CultureInfo.CurrentCulture.TextInfo.ANSICodePage, CultureInfo.CurrentCulture.TextInfo.OEMCodePage }.Select(CodePagesEncodingProvider.Instance.GetEncoding).OfType<Encoding>()];

    /// <summary>Whether a text is the record's with its UTF-8 read as another encoding.</summary>
    static bool Garbled(string cell, string text) => Others.Any(e => e.GetString(Encoding.UTF8.GetBytes(text)) == cell);

    /// <summary>Whether a text is the record's as a program writes it that hasn't got all of its letters: with a ?, the sign for a lost letter, or a letter like it (a plain ' for a curly one).</summary>
    static bool Lost(string cell, string text) => cell.Contains('\uFFFD') || Others.Any(e => e.GetString(e.GetBytes(text)) == cell)
        || cell.Length == text.Length && cell.Zip(text).All(c => c.First == c.Second || c.First == '?' && !char.IsAscii(c.Second));

    // ---- the value that a changed cell gives

    static readonly Regex Record = new(@"^\s*(?<name>.*?)\s*\[(?<key>[0-9A-Fa-f]{6}:[^\]]+)\]\s*\z", RegexOptions.CultureInvariant);
    /// <summary>What `find --tsv` writes for a line break, a tab and the like (SafeText.Escape).</summary>
    static readonly Regex Escape = new(@"\\(?:[nrt]|u[0-9a-f]{4})", RegexOptions.CultureInvariant);

    /// <summary>The cell as --set takes it: without the ' that `find` puts before a text like a formula, and with the kind of line break that the record's text has.</summary>
    static string ValueOf(string cell, FindWhere.Filter field, List<object?>? values, string own)
    {
        if (cell.Length > 1 && cell[0] == '\'' && cell[1] is '=' or '+' or '-' or '@' && !own.StartsWith('\'')) cell = cell[1..];
        var isText = values is [string or ITranslatedStringGetter] || field.Declared is { } t && (t == typeof(string) || typeof(ITranslatedStringGetter).IsAssignableFrom(t));
        return isText ? TextImport.WithBreaksOf(own, cell) : Whole(cell.Trim(), values is [{ } held] ? held.GetType() : field.Declared!);
    }

    // ---- the changes

    /// <summary>One change for each column with a changed cell.</summary>
    /// <param name="read">the change that --set makes with a field and a value</param>
    public List<Column> Changes(Func<BulkChange, FieldChange> read) => changed.ConvertAll(c =>
    {
        var (line, text) = c.Cells.Values.First();
        return new Column(this, c.Field, c.Cells, read, At(line, () => read(new(BulkEdit.Set, c.Field, text))));
    });

    /// <summary>The changed cells of one column.</summary>
    /// <param name="first">the change for one of the cells</param>
    public sealed class Column(TableImport table, string field, Dictionary<FormKey, (int Line, string Text)> cells, Func<BulkChange, FieldChange> read, FieldChange first) : FieldChange(new(Option, field, ""), first.Top, first.Shown)
    {
        readonly Dictionary<string, FieldChange> sets = [];

        public override IEnumerable<FormKey> Named => sets.Values.SelectMany(s => s.Named);

        public override Carried Apply(EditRun run, ChosenRecord rec, List<(string Type, byte[] Data)> fields)
        {
            if (!cells.TryGetValue(rec.Key, out var cell)) return Carried.No(Said.Already);
            return table.At(cell.Line, () =>
            {
                if (!sets.TryGetValue(cell.Text, out var set))
                {
                    var value = cell.Text;
                    if (table.links.Contains(field) && Record.Match(value) is { Success: true, Groups: var g } && FormKey.TryFactory(g["key"].Value, out var key))
                    {
                        // a link as `find` writes it. Who types another name and leaves the old number may mean either
                        if (g["name"].Value is { Length: > 0 } name && run.Target(key.ToString(), Option).EditorId is var its && !name.Equals(its, StringComparison.OrdinalIgnoreCase))
                            throw new EditRefusedException($"\"{SafeText.OneLine(value)}\" names two records, because {key} is {SafeText.OneLine(its ?? "a record without an EditorID")}.", "Give the EditorID or the FormKey alone.");
                        value = key.ToString();
                    }
                    set = read(new(BulkEdit.Set, field, value));
                    set.Ready(run);
                    sets[cell.Text] = set;
                }
                var its2 = set.Apply(run, rec, fields);
                return its2.Said.Refusal is { } no ? throw new EditRefusedException($"{rec.Shown} can't get this {Shown}: {no}.", its2.Said.Fix ?? BulkEdit.LeaveOut) : its2;
            });
        }
    }

    /// <summary>Names the line in a refusal.</summary>
    T At<T>(int line, Func<T> make)
    {
        try { return make(); }
        catch (EditRefusedException e) { throw new EditRefusedException($"Line {line} of {shown}: {e.Reason}", $"{e.Fix} Nothing was changed."); }
    }
}
