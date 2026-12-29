// Packed data (REFL and the other reflection blocks) for `edit` (0.42.0): one change inside a block. The way to the value is walked down, and every group and
// list on it is made anew around the new value; ReflectionWriter then writes the block. The numbers and texts beside it stay as they are.
using System.Globalization;
using Mutagen.Bethesda.Plugins;

namespace SfModCheck;

/// <summary>What to do at a path inside a block.</summary>
enum ReflectionWish { Set, Clear, AddRow, RemoveRow, MoveRow }

static class ReflectionEdit
{
    /// <summary>Said wherever a block was changed, until somebody has loaded one in the game.</summary>
    internal const string NotTried = "The packed data that sf-mod-check writes has not yet been tried in the game: look at the changed object in the game before you share the mod.";

    /// <summary>What stands for a value that isn't there: a row that went, and a part that a difference block leaves to its parent.</summary>
    internal const string Removed = "(removed)", Absent = "(not held)";

    /// <summary>What stands behind an old value that the block didn't hold and its parent has. A text ends with its quote and a link with its bracket, so it is
    /// never the end of a value itself.</summary>
    internal const string OfParent = " (the parent's)";

    /// <summary>One change inside a block. Returns the new block, with the old and the new value as text, or why it can't be done.</summary>
    /// <param name="path">what stands after the block's own name; [last] is Index -1</param>
    /// <param name="value">the value as typed, the row to copy or the place to move to; null when the wish has none</param>
    /// <param name="link">the number that the plugin stores for a record as typed; null when there is no such record</param>
    /// <param name="shown">a stored number as the report shows its record</param>
    /// <param name="from">the other records' blocks; without them a new class, a new name and a parent's value aren't known</param>
    internal static (byte[]? Block, string Old, string New, string? Refusal) Apply(byte[] block, IReadOnlyList<(string Name, int? Index, string? Member, string? Value)> path,
        ReflectionWish wish, string? value, Func<string, uint?> link, Func<uint, string> shown, PackedSources.Of? from = null)
    {
        if (PackedData.Read(block) is not var (data, root) || !ReflectionWriter.Write(block, data, [root]).AsSpan().SequenceEqual(block))
            return (null, "", "", "sf-mod-check can't read the block to its last byte and write it back the same, so nothing in it can be changed by name: --set-raw gives it new bytes whole");
        try
        {
            var change = new Change(data, root, path, wish, value ?? "", link, shown, from);
            var now = change.At(root, 0, new("", null, null));
            if (change.Adopt is var (other, fitted))   // the block has no class for the new row: it gets the names and classes of a block that has one
            {
                (block, data) = (other.Bytes, other.Data);
                change = new Change(data, fitted, path, wish, value ?? "", link, shown, from);
                now = change.At(fitted, 0, new("", null, null));
            }
            var made = ReflectionWriter.Write(block, data, [now]);
            return PackedData.Read(made) != null ? (made, change.Old, change.New, null)
                : (null, "", "", "sf-mod-check couldn't read the block to its last byte with this change in it, so it leaves the block alone: --set-raw gives it new bytes whole");
        }
        catch (Refused e) { return (null, "", "", e.Message); }
    }

    sealed class Refused(string why) : Exception(why);

    /// <summary>Where a value stands: its path as text, and the field that holds it.</summary>
    readonly record struct Place(string Text, ReflectionClass? Of, ReflectionField? Field)
    {
        public string Name => Text.Length > 0 ? Text : "the block";
    }

    sealed class Change(ReflectionData data, ReflectionValue root, IReadOnlyList<(string Name, int? Index, string? Member, string? Value)> path, ReflectionWish wish, string value,
        Func<string, uint?> link, Func<uint, string> shown, PackedSources.Of? from)
    {
        public string Old = "", New = "";
        /// <summary>Set when the change needs the classes of this block; with the values in its terms.</summary>
        public (PackedSources.Block Block, ReflectionValue Root)? Adopt;
        const uint None = (uint)ReflectionBuiltInType.None, Link = (uint)ReflectionBuiltInType.UInt32, Ref = (uint)ReflectionBuiltInType.Ref, Text = (uint)ReflectionBuiltInType.String;

        readonly List<(string? Part, int? Row, string? Member, string? Value)> steps = [.. path.SelectMany(p => p.Index != null || p.Member != null
            ? ((string?, int?, string?, string?)[])[(p.Name, null, null, null), (null, p.Index, p.Member, p.Value)] : [(p.Name, null, null, null)])];

        /// <summary>The value with the change made in it, from step `at` on.</summary>
        public ReflectionValue At(ReflectionValue v, int at, Place here)
        {
            if (v is ReflectionUser u) return u with { Values = [At(u.Values[0], at, here)] };
            if (v is ReflectionRef { Target: not (null or ReflectionScalar) } r) return r with { Target = At(r.Target, at, here) };
            if (at == steps.Count) return End(v, here);
            var step = steps[at];
            if (step.Part is not { } name) return Row(v, at, here);
            if (v is ReflectionList or ReflectionMap) throw new Refused($"{here.Name} is a list with {Count(v)}: name one of them, such as {here.Text}[0]{Below(at)}");
            if (v is not ReflectionObject o) throw new Refused($"{here.Name} {(v is ReflectionRef { Target: null } ? "holds nothing" : "is a single value")} and has no part \"{name}\"");
            int index = o.Class.Fields.ToList().FindIndex(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
                throw new Refused(name.Equals(PackedData.Class, StringComparison.OrdinalIgnoreCase) ? $"{here.Name}'s {PackedData.Class} says what kind of row it is: add a copy of a row of the other kind instead"
                    : $"{here.Name} has no part \"{name}\", only {string.Join(", ", o.Class.Fields.Select(f => f.Name))}");
            var field = o.Class.Fields[index];
            var there = new Place(here.Text.Length > 0 ? $"{here.Text}.{field.Name}" : field.Name, o.Class, field);
            if (o.Position == PackedData.Spread && field.TypeId == Ref) throw new Refused($"{there.Text} is empty in every record of the game, so sf-mod-check doesn't know how one is stored");
            if (field.Name == "pParent") throw new Refused($"{there.Text} says which record this one builds on, and a record names that one a second time outside the block, so it can't be changed here");
            var held = o.Members.FirstOrDefault(m => m.FieldIndex == index);
            if (held != null && wish == ReflectionWish.Clear && at == steps.Count - 1 && o.IsDiff && steps.Take(at).All(s => s.Part != null))   // a row has all its parts, also in a difference block
            {
                (Old, New) = (Show(held.Value), Absent);
                return o with { Members = [.. o.Members.Where(m => m != held)] };
            }
            var now = At(held?.Value ?? NotHeld(there, at + 1), at + 1, there);
            if (held == null && at == steps.Count - 1) Old = InParent();
            return o with { Members = [.. o.Members.Where(m => m != held).Append(new(index, field, now)).OrderBy(m => m.FieldIndex)] };
        }

        /// <summary>The rest of the path behind step `at`, for an example.</summary>
        string Below(int at) => string.Concat(steps.Skip(at).Select(s => s.Part is { } p ? "." + p : ""));

        // ---- rows

        /// <summary>The rows of a list, or of a map, whose rows have a key; With puts them back.</summary>
        static List<(ReflectionValue? Key, ReflectionValue Value)> Rows(ReflectionValue list) => list is ReflectionMap m ? [.. m.Pairs.Select(p => (p.Key, p.Value))] : [.. ((ReflectionList)list).Items.Select(i => ((ReflectionValue?)null, i))];

        static string Count(ReflectionValue list) => $"{Rows(list).Count} rows";

        ReflectionValue Row(ReflectionValue v, int at, Place here)
        {
            if (v is not (ReflectionList or ReflectionMap)) throw new Refused($"{here.Name} isn't a list, so it has no rows");
            var rows = Rows(v);
            var i = Pick(rows, steps[at].Row, steps[at].Member, steps[at].Value, here);
            var row = rows[i];
            var there = here with { Text = $"{here.Text}[{i}]" };
            if (at == steps.Count - 1 && wish is ReflectionWish.RemoveRow or ReflectionWish.MoveRow)
            {
                rows.RemoveAt(i);
                if (wish == ReflectionWish.RemoveRow) (Old, New) = (Show(row), Removed);
                else
                {
                    var to = rows.Count;
                    if (value.Trim() != "last" && (!int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out to) || to > rows.Count))
                        throw new Refused($"{here.Name} has no place \"{SafeText.OneLine(value.Trim())}\": give a number from 0 to {rows.Count}, or last");
                    rows.Insert(to, row);
                    (Old, New) = ($"row {i}", $"row {to}");
                }
                return With(v, rows);
            }
            if (row.Key is not { } key) rows[i] = (null, At(row.Value, at + 1, there));
            else if (at == steps.Count - 1) throw Group(there, [PackedData.Key, PackedData.Value]);
            else if (Side(steps[at + 1].Part) is not { } side) throw new Refused($"{there.Text} has no part \"{steps[at + 1].Part}\", only {PackedData.Key} and {PackedData.Value}");
            else
            {
                there = there with { Text = $"{there.Text}.{side}" };
                rows[i] = side == PackedData.Key ? (At(key, at + 2, there), row.Value) : (key, At(row.Value, at + 2, there));
                if (side == PackedData.Key) RefuseTwice(rows, i, here);
            }
            return With(v, rows);
        }

        /// <summary>Which side of a map's row a name means.</summary>
        static string? Side(string? name) => PackedData.Key.Equals(name, StringComparison.OrdinalIgnoreCase) ? PackedData.Key : PackedData.Value.Equals(name, StringComparison.OrdinalIgnoreCase) ? PackedData.Value : null;

        static Refused Group(Place here, IEnumerable<string> parts) => new($"{here.Name} is a group of values: name one of them ({string.Join(", ", parts)})");

        void RefuseTwice(List<(ReflectionValue? Key, ReflectionValue Value)> rows, int i, Place here)
        {
            var key = Show(rows[i].Key!);   // a text or a group
            if (Enumerable.Range(0, rows.Count).FirstOrDefault(r => r != i && Show(rows[r].Key!) == key, -1) is >= 0 and var other)
                throw new Refused($"{here.Name}[{other}] has that {PackedData.Key} already, and each row needs its own");
        }

        int Pick(List<(ReflectionValue? Key, ReflectionValue Value)> rows, int? index, string? member, string? want, Place here)
        {
            if (member == null)
            {
                var i = index == -1 ? rows.Count - 1 : index!.Value;
                return i >= 0 && i < rows.Count ? i : throw new Refused(rows.Count == 0 ? $"{here.Name} has no rows" : $"{here.Name} has no row {i}: its rows are 0 to {rows.Count - 1}");
            }
            var fit = Enumerable.Range(0, rows.Count).Where(i => Part(rows[i], member) is var (its, plainLink) && IsIt(its, plainLink, want!)).ToList();
            return fit is [var one] ? one : throw new Refused($"{(fit.Count == 0 ? "no row" : $"{fit.Count} rows")} of {here.Name} {(fit.Count == 0 ? "has" : "have")} {member} = {SafeText.OneLine(want!)}, and it must be one: name the row by its number");
        }

        static (ReflectionValue Value, bool PlainLink)? Part((ReflectionValue? Key, ReflectionValue Value) row, string member)
        {
            var names = member.Split('.');
            if (row.Key == null) return Held(row.Value, names);
            return Side(names[0]) is { } side ? Held(side == PackedData.Key ? row.Key : row.Value, names[1..]) : null;
        }

        /// <summary>What a value holds at this path of parts, and whether that is a link that is stored as a plain number; null when it holds nothing there.</summary>
        static (ReflectionValue Value, bool PlainLink)? Held(ReflectionValue v, IEnumerable<string> names)
        {
            var plainLink = false;
            foreach (var name in names)
            {
                if (Bare(v) is not ReflectionObject o || o.Members.FirstOrDefault(m => m.Field.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } its) return null;
                (v, plainLink) = (its.Value, PackedData.IsLink(o.Class, its.Field));
            }
            return (v, plainLink);
        }

        static ReflectionValue? Bare(ReflectionValue? v) => v switch { ReflectionUser u => u.Values[0], ReflectionRef { Target: not ReflectionScalar } r => Bare(r.Target), _ => v };

        bool IsIt(ReflectionValue v, bool plainLink, string want) => v switch
        {
            ReflectionScalar { Value: uint number } when plainLink => link(want.Trim()) == number,
            ReflectionRef { Target: ReflectionScalar { Value: uint number } } r when PackedData.IsLink(r) => link(want.Trim()) == number,
            ReflectionRef { Target: { } to } => IsIt(to, false, want),
            ReflectionScalar { Value: string s } => s.Equals(want, StringComparison.OrdinalIgnoreCase),
            ReflectionScalar s => FieldSet.Parse(s.Value.GetType(), want) is { } its && FieldSet.Same(s.Value, its),
            _ => false,
        };

        static ReflectionValue With(ReflectionValue list, List<(ReflectionValue? Key, ReflectionValue Value)> rows) => list switch
        {
            ReflectionList l => l with { ItemTypeId = rows.Count == 0 ? None : l.ItemTypeId, Items = [.. rows.Select(r => r.Value)] },
            ReflectionMap m => m with { KeyTypeId = rows.Count == 0 ? None : m.KeyTypeId, ValueTypeId = rows.Count == 0 ? None : m.ValueTypeId, Pairs = [.. rows.Select(r => new KeyValuePair<ReflectionValue, ReflectionValue>(r.Key!, r.Value))] },
            _ => list,
        };

        /// <summary>What can be done in place of an empty row that can't be added, as the end of the refusal.</summary>
        string instead = "";

        /// <summary>A new row at the end of a list.</summary>
        ReflectionValue Add(ReflectionValue v, Place here)
        {
            var (types, rows) = (v, Rows(v));
            instead = rows.Count == 0 ? ", and there is no row to copy: change a record of this type that has a row there instead"
                : v is ReflectionMap ? $", and a copy can't either, because each row needs its own {PackedData.Key}: change a row that is there instead" : $": add a copy of a row instead, such as {here.Text}=[0]";
            (ReflectionValue? Key, ReflectionValue Value) row;
            if (value.Trim().Length > 0)
            {
                if (FieldPath.Read("Row" + value.Trim(), out _) is not [{ Picks: true } pick]) throw new Refused($"\"{SafeText.OneLine(value.Trim())}\" isn't a row of {here.Name}: write its number, such as [0]");
                if (v is ReflectionMap && rows.Count > 0) Empty(rows[0], here);   // when that can't be done either, its refusal says so
                if (v is ReflectionMap) throw new Refused($"each row of {here.Name} needs its own {PackedData.Key}, so a copy can't be added: add an empty row and set its parts");
                row = rows[Pick(rows, pick.Last ? -1 : pick.Index, pick.MemberShown, pick.Value, here)];
            }
            else if (rows.Count > 0) row = Empty(rows[0], here);
            else
            {
                var examples = (from?.Examples(here.Of!.Name, here.Field!.Name) ?? []).Where(x => x.Value is ReflectionList or ReflectionMap).Select(x => (x.Block, Row: Fit(With(x.Value, [Rows(x.Value)[0]]), x.Block.Data, x.Block.Data, IsDiff(root)))).Where(x => x.Row != null).ToList();
                if (examples.Select(x => Fit(x.Row!, x.Block.Data, data, IsDiff(root))).FirstOrDefault(x => x != null) is not { } like)
                {
                    foreach (var (b, _) in examples)
                        if (Fit(root, data, b.Data, IsDiff(root)) is { } fitted)
                        {
                            Adopt = (b, fitted);
                            return v;
                        }
                    throw new Refused($"{here.Name} is empty, and no record of this type in the plugin and its masters shows how a row of it is built");
                }
                (types, row) = (like, Empty(Rows(like)[0], here));
            }
            rows.Add(row);
            if (row.Key != null) RefuseTwice(rows, rows.Count - 1, here);
            New = $"row {rows.Count - 1}: {Show(row)}";
            return With(types, rows);
        }

        (ReflectionValue?, ReflectionValue) Empty((ReflectionValue? Key, ReflectionValue Value) like, Place here) => (like.Key == null ? null : Blank(like.Key, here), Blank(like.Value, here));

        /// <summary>A row built like this one, with nothing in it: 0, false, no text, no link, no rows.</summary>
        ReflectionValue Blank(ReflectionValue v, Place here, ReflectionField? field = null)
        {
            Refused Full(string what) => new($"an empty row can't be added to {here.Name}, because {what} can't be empty{instead}");
            switch (v)
            {
                case ReflectionScalar { Value: string } when field is { MemorySize: < 8 }: throw Full($"its {field.Name}, a named value,");
                case ReflectionScalar s: return s with { Value = s.Value is string ? "" : Convert.ChangeType(0, s.Value.GetType(), CultureInfo.InvariantCulture) };
                case ReflectionRef r when PackedData.IsLink(r): return r with { Target = Blank(r.Target!, here) };
                case ReflectionRef: throw Full(field == null ? "a row of several kinds" : $"its {field.Name}, a value of several kinds,");
                case ReflectionUser u: return u with { Values = [Blank(u.Values[0], here)] };
                case ReflectionObject o: return o with { Members = [.. o.Members.Select(m => m with { Value = Blank(m.Value, here, m.Field) })] };
                default: return With(v, []);
            }
        }

        // ---- classes

        static ReflectionClass? ClassIn(ReflectionData other, ReflectionClass c) => other.Classes.FirstOrDefault(x => x.Name == c.Name && x.Fields.Select(Definition).SequenceEqual(c.Fields.Select(Definition)));

        static (string, string, ushort) Definition(ReflectionField f) => (f.Name, f.TypeName, f.MemorySize);

        static bool IsDiff(ReflectionValue block) => block is ReflectionObject { IsDiff: true };

        /// <summary>A value of one block in the terms of another one, whose classes have other numbers; null when that one lacks a class, or when a whole block
        /// would get a group without all its parts.</summary>
        /// <param name="diff">whether the value goes into a difference block: every group in one is stored with the numbers of its parts</param>
        static ReflectionValue? Fit(ReflectionValue v, ReflectionData mine, ReflectionData other, bool diff)
        {
            bool lacks = false;
            var now = In(v);
            return lacks ? null : now;

            ReflectionClass In1(ReflectionClass c)
            {
                if (ClassIn(other, c) is { } its) return its;
                lacks = true;
                return c;
            }
            bool Form(ReflectionObject o)
            {
                if (o.Position == PackedData.Spread) return o.IsDiff;   // its values stand one after another in both
                lacks |= !diff && o.Members.Count < o.Class.Fields.Count;
                return diff;
            }
            uint Id(uint type) => mine.Classes.FirstOrDefault(c => c.NameId == type) is { } c ? In1(c).NameId : type;
            ReflectionValue In(ReflectionValue x) => x switch
            {
                ReflectionObject o when In1(o.Class) is var c => o with { TypeId = c.NameId, Class = c, IsDiff = Form(o), Members = [.. o.Members.Select(m => new ReflectionMember(m.FieldIndex, lacks ? m.Field : c.Fields[m.FieldIndex], In(m.Value)))] },
                ReflectionUser u when In1(u.Class) is var c => u with { TypeId = c.NameId, Class = c, IsDiff = diff, Values = [In(u.Values[0])] },
                ReflectionRef r => r with { TargetTypeId = Id(r.TargetTypeId), Target = r.Target == null ? null : In(r.Target) },
                ReflectionList l => l with { ItemTypeId = Id(l.ItemTypeId), Items = [.. l.Items.Select(In)] },
                ReflectionMap m => m with { KeyTypeId = Id(m.KeyTypeId), ValueTypeId = Id(m.ValueTypeId), Pairs = [.. m.Pairs.Select(p => new KeyValuePair<ReflectionValue, ReflectionValue>(In(p.Key), In(p.Value)))] },
                _ => x,
            };
        }

        // ---- a part that a difference block doesn't hold

        /// <summary>An empty value for a part that the record leaves to its parent, to go on in.</summary>
        ReflectionValue NotHeld(Place there, int at)
        {
            var field = there.Field!;
            if (wish != ReflectionWish.Set) throw new Refused($"the block doesn't hold {there.Text}: {(wish == ReflectionWish.Clear ? "it is left out already" : "its rows are the parent's, and they can't be changed from here")}");
            if (data.Classes.FirstOrDefault(c => c.NameId == field.TypeId) is { IsUser: false } c) return new ReflectionObject(c.NameId, 0, c, true, []);
            if (field.TypeId == Ref && from?.Examples(there.Of!.Name, field.Name).Any(x => x.Value is ReflectionRef r && PackedData.IsLink(r)) == true) return new ReflectionRef(Ref, 0, Link, new ReflectionScalar(Link, 0, 0u));
            object? none = (ReflectionBuiltInType)field.TypeId switch
            {
                ReflectionBuiltInType.String => "", ReflectionBuiltInType.Bool => false, ReflectionBuiltInType.Int8 => (sbyte)0, ReflectionBuiltInType.UInt8 => (byte)0, ReflectionBuiltInType.Int16 => (short)0,
                ReflectionBuiltInType.UInt16 => (ushort)0, ReflectionBuiltInType.Int32 => 0, ReflectionBuiltInType.UInt32 => 0u, ReflectionBuiltInType.Int64 => 0L, ReflectionBuiltInType.UInt64 => 0UL,
                ReflectionBuiltInType.Float => 0f, ReflectionBuiltInType.Double => 0d, _ => null,
            };
            return none != null ? new ReflectionScalar(field.TypeId, 0, none) : throw new Refused($"the block doesn't hold {there.Text}, and only a number, a text, a named value or a link can be put into it from here");
        }

        /// <summary>The value that the record has from its parent.</summary>
        string InParent()
        {
            foreach (var parent in from?.Parents() ?? [])
                if (Held(parent.Root, steps.Select(s => s.Part!)) is var (its, plainLink))
                {
                    string Its(uint number) => $"[{SafeText.OneLine(PluginEdit.KeyFor(parent.Ids, number).ToString())}]";   // the parent's plugin has numbers of its own
                    return $"{Show(its, plainLink || its is ReflectionRef ? Its : null)}{OfParent}";
                }
            return Absent;
        }

        // ---- values

        ReflectionValue End(ReflectionValue v, Place here)
        {
            var isList = v is ReflectionList or ReflectionMap;
            if (wish == ReflectionWish.AddRow) return isList ? Add(v, here) : throw new Refused($"{here.Name} isn't a list, so it can't get a row");
            if (wish is ReflectionWish.RemoveRow or ReflectionWish.MoveRow) throw new Refused($"{here.Name} isn't a row of a list");
            if (v is ReflectionObject own) throw Group(here, own.Class.Fields.Select(f => f.Name));
            if (isList && wish == ReflectionWish.Set) throw new Refused($"{here.Name} is a list with {Count(v)}: set a part of one of them, or add, move or remove a row");
            var plainLink = here is { Of: { } of, Field: { } field } && !isList && PackedData.IsLink(of, field);
            var now = v switch
            {
                ReflectionRef { Target: null } => throw new Refused($"{here.Name} holds nothing, and the block doesn't say what kind of value goes there"),
                ReflectionRef r when PackedData.IsLink(r) => r with { Target = NewLink((ReflectionScalar)r.Target!) },
                ReflectionRef r => r with { Target = NewValue((ReflectionScalar)r.Target!, here) },
                ReflectionScalar s => plainLink ? NewLink(s) : NewValue(s, here),
                _ => With(v, []),
            };
            (Old, New) = (Show(v, plainLink ? shown : null), Show(now, plainLink ? shown : null));
            return now;
        }

        ReflectionScalar NewLink(ReflectionScalar old) => old with
        {
            Value = wish == ReflectionWish.Clear ? 0u : link(value.Trim()) ?? throw new Refused($"there is no record \"{SafeText.OneLine(value.Trim())}\" in the plugin or its masters: give an EditorID or a FormKey (--clear sets a link to none)"),
        };

        ReflectionScalar NewValue(ReflectionScalar old, Place here)
        {
            var typed = value.Trim();
            var named = old.Value is string && here.Field is { TypeId: Text, MemorySize: < 8 };
            if (wish == ReflectionWish.Clear) return old.Value is string && !named ? old with { Value = "" } : throw new Refused($"{here.Name} always has a value: give it another one with --set");
            switch (old.Value)
            {
                case string was when named:
                    if (typed == was) return old;
                    var known = from?.Names(here.Of!.Name, here.Field!.Name) ?? [];
                    return old with { Value = known.FirstOrDefault(k => k.Equals(typed, StringComparison.OrdinalIgnoreCase)) ?? throw new Refused($"{here.Name} is a named value, and \"{SafeText.OneLine(typed)}\" isn't one that this type of record has in the plugin or its masters"
                        + $" ({string.Join(", ", known.Append(was).Where(k => k.Length > 0).Distinct().Order(StringComparer.Ordinal).Select(SafeText.OneLine))})") };
                case string:
                    if (value.Any(c => c is < ' ' or > '~') || value.Length >= ushort.MaxValue) throw new Refused($"{here.Name} is a text of up to {ushort.MaxValue - 1:N0} plain letters, digits and signs (ASCII), which \"{SafeText.OneLine(value)}\" isn't");
                    return old with { Value = value };
                default:
                    var type = old.Value.GetType();
                    return old with { Value = FieldSet.Parse(type, typed) ?? throw new Refused($"{here.Name} is {(old.Value is bool ? "true or false" : old.Value is float or double ? "a number with a point, such as 2.5"
                        : $"a whole number from {type.GetField("MinValue")!.GetValue(null)} to {type.GetField("MaxValue")!.GetValue(null)}")}, and \"{SafeText.OneLine(typed)}\" isn't one it can hold") };
            }
        }

        static string Plain(object value) => Convert.ToString(value, CultureInfo.InvariantCulture)!;

        string Show((ReflectionValue? Key, ReflectionValue Value) row) => row.Key == null ? Show(row.Value) : $"{{{PackedData.Key}={Show(row.Key)}, {PackedData.Value}={Show(row.Value)}}}";

        /// <summary>A value as the report shows it.</summary>
        /// <param name="number">for a link: a stored number as text</param>
        string Show(ReflectionValue v, Func<uint, string>? number = null) => v switch
        {
            ReflectionRef r when PackedData.IsLink(r) => Show(r.Target!, number ?? shown),
            ReflectionScalar { Value: uint n } when number != null => n == 0 ? "none" : number(n),
            ReflectionScalar { Value: string s } => $"\"{SafeText.OneLine(s)}\"",
            ReflectionScalar s => Plain(s.Value),
            ReflectionRef r => r.Target == null ? "none" : Show(r.Target),
            ReflectionUser u => Show(u.Values[0]),
            ReflectionList or ReflectionMap => $"[{string.Join(", ", Rows(v).Select(Show))}]",
            ReflectionObject o => $"{{{string.Join(", ", o.Members.Select(m => $"{m.Field.Name}={Show(m.Value, PackedData.IsLink(o.Class, m.Field) ? shown : null)}"))}}}",
            _ => "",
        };
    }
}
