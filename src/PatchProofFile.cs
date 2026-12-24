// The patch proof's expectation file (JSON) and the text of a value in it. PatchProof.cs compares and prints.
// A value's text is written in full, with no limit on length or depth: a cut text would let a change past the cut go by.
using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One expected change. Field: a field name (Value) or a deeper path as the report prints it; it covers every
/// change at or below it. Change: the kind of change (null = any). Value: the patch's value there, as text or a JSON number
/// or true/false. Adds and Removes: entries of the list Field, each as the report prints it, or only the FormID of the
/// record the entry names.</summary>
public sealed class ExpectedChange
{
    public required string Field { get; init; }
    public string? Change { get; init; }
    public JsonElement? Value { get; init; }
    public List<string>? Adds { get; init; }
    public List<string>? Removes { get; init; }

    [JsonIgnore]
    public string? ValueText => Value is not { } v ? null : v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(),
        JsonValueKind.True => "True",
        JsonValueKind.False => "False",
        _ => v.GetRawText(),
    };
}

/// <summary>One override the patch should have. Record: FormID and file (000801:Base.esm) or EditorID. Against: the master
/// whose copy it is compared with (null = the newest). Changes empty: it should be the same as the master's copy.
/// Subrecords: every subrecord type whose bytes differ (null = not given, so the bytes can't be judged).</summary>
public sealed class ExpectedRecord
{
    public required string Record { get; init; }
    /// <summary>For the reader only, as EditorId is.</summary>
    public string? Type { get; init; }
    public string? EditorId { get; init; }
    public string? Against { get; init; }
    public List<ExpectedChange> Changes { get; init; } = [];
    public List<string>? Subrecords { get; init; }
}

/// <summary>A record the patch adds.</summary>
public sealed class ExpectedNew
{
    public required string Record { get; init; }
    public string? Type { get; init; }
    public string? EditorId { get; init; }
}

public sealed class PatchExpectations
{
    public const int CurrentFormat = 1;
    public required int Format { get; init; }
    /// <summary>The patch's file name.</summary>
    public required string Patch { get; init; }
    /// <summary>The master every override is compared with when that master has the record (null = the newest copy).</summary>
    public string? Against { get; init; }
    public List<ExpectedRecord> Records { get; init; } = [];
    public List<ExpectedNew> NewRecords { get; init; } = [];

    /// <summary>What a change's "change" may say.</summary>
    public static readonly string[] Kinds = ["changed", "added", "removed", "reordered", "translations dropped", "translations added", "deleted", "moved"];

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,   // a misspelled name is an error, not a rule left out
        AllowDuplicateProperties = false,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Options) + "\n";

    /// <summary>Reads an expectation file; null and the reason when it can't be used.</summary>
    public static PatchExpectations? Read(string path, out string? error)
    {
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error = $"{path} can't be read ({e.Message})"; return null; }
        var x = Parse(text, out var why);
        error = why == null ? null : $"{path}: {why}";
        return x;
    }

    public static PatchExpectations? Parse(string json, out string? error)
    {
        PatchExpectations? x;
        try
        {
            // null would read as "not given", which lets any change through
            using (var doc = JsonDocument.Parse(json, new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }))
                if (NullAt(doc.RootElement, "the file") is { } at) { error = $"{at} is null; leave it out (for a value the patch clears, give \"change\": \"removed\")"; return null; }
            x = JsonSerializer.Deserialize<PatchExpectations>(json, Options);
        }
        catch (JsonException e) { error = $"not a usable expectation file: {SafeText.OneLine(e.Message)}"; return null; }
        error = Problem(x!);
        return error == null ? x : null;
    }

    /// <summary>Where the first null is, or null when there is none.</summary>
    static string? NullAt(JsonElement e, string at) => e.ValueKind switch
    {
        JsonValueKind.Null => at,
        JsonValueKind.Object => e.EnumerateObject().Select(p => NullAt(p.Value, $"\"{p.Name}\" in {at}")).FirstOrDefault(p => p != null),
        JsonValueKind.Array => e.EnumerateArray().Select((x, i) => NullAt(x, $"entry {i + 1} of {at}")).FirstOrDefault(p => p != null),
        _ => null,
    };

    static string? Problem(PatchExpectations x)
    {
        if (x.Format != CurrentFormat) return $"\"format\" is {x.Format}; this version reads format {CurrentFormat}";
        if (x.Patch.Length == 0 || x.Records.Any(r => r.Record.Length == 0) || x.NewRecords.Any(n => n.Record.Length == 0)) return "\"patch\" or a \"record\" is empty";
        foreach (var r in x.Records)
        {
            foreach (var c in r.Changes)
            {
                if (c.Field.Length == 0) return $"{r.Record}: a change has no \"field\"";
                var at = $"{r.Record}, {c.Field}";
                if (c.Change != null && !Kinds.Contains(c.Change)) return $"{at}: \"change\" is \"{c.Change}\"; it can be {string.Join(", ", Kinds)}";
                if (c.Value is { ValueKind: JsonValueKind.Array or JsonValueKind.Object }) return $"{at}: \"value\" must be text, a number, true or false";
                bool entries = c.Adds != null || c.Removes != null;
                if (entries && (c.Adds?.Count ?? 0) + (c.Removes?.Count ?? 0) == 0) return $"{at}: \"adds\" and \"removes\" name no entry";
                if (entries && (c.Value != null || c.Change != null)) return $"{at}: give \"adds\" or \"removes\", or \"value\" and \"change\", not both";
            }
        }
        return null;
    }
}

/// <summary>A value found by the path TriageDetail printed for it. List: the path of the list it is an entry of, or null
/// (also for one half of a male and female pair).</summary>
public sealed record FoundValue(object? Value, string? List);

public static class PatchValues
{
    /// <summary>The members TriageDetail walks, so its paths can be followed.</summary>
    static readonly DeepCompare Walk = TriageDetail.NoPadding;

    /// <summary>The value at a path below a field's value, or null when the path leads nowhere.</summary>
    public static FoundValue? Find(string field, object? value, string path) =>
        path.StartsWith(field, StringComparison.Ordinal) ? Find(Misread.Value(null, field, value), path, field.Length, null) : null;

    static FoundValue? Find(object? v, string path, int at, string? list)
    {
        if (at == path.Length) return new(v, list);
        if (v is null) return null;
        if (path[at] == '.')
        {
            var t = v.GetType();
            foreach (var (name, get) in Walk.Properties(t).Select(p => (p.Name, (Func<object, object?>)(x => Misread.Get(p, x))))
                         .Concat(Walk.Fields(t).Select(f => (f.Name, (Func<object, object?>)f.GetValue))))
            {
                int end = at + 1 + name.Length;
                if (string.CompareOrdinal(path, at + 1, name, 0, name.Length) != 0 || end > path.Length || end < path.Length && path[end] is not ('.' or '[')) continue;
                if (Find(get(v), path, end, null) is { } found) return found;
            }
            return null;
        }
        if (path[at] != '[' || v is not IEnumerable e) return null;
        int i = 0;
        var inList = IsList(v) ? path[..at] : null;
        foreach (var x in e.Cast<object?>())
        {
            var labels = TriageDetail.Keys.Select(k => TriageDetail.KeyValue(x, k) is { } kv ? $"[{k} {kv}]" : null).Prepend($"[{i++}]");
            foreach (var l in labels)
                if (l != null && string.CompareOrdinal(path, at, l, 0, l.Length) == 0 && Find(x, path, at + l.Length, inList) is { } found) return found;
        }
        return null;
    }

    /// <summary>A value's whole text: two values the field compare tells apart have different texts. Members that aren't
    /// set are left out. Throws when a member can't be read.</summary>
    public static string Text(object? v)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;   // Noggog's points and vectors print with the current one
        try
        {
            if (v is string s) return s;
            if (v is ITranslatedStringGetter t) return t.String ?? "";
            var sb = new StringBuilder();
            Put(sb, v, 0);
            return sb.ToString();
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    static void Put(StringBuilder sb, object? v, int depth)
    {
        switch (v)
        {
            case null: sb.Append("(not set)"); return;
            case string s: Quote(sb, s); return;
            case ITranslatedStringGetter ts: Quote(sb, ts.String ?? ""); return;
            case IFormLinkGetter fl: sb.Append(fl.IsNull ? "(no record)" : fl.FormKey.ToString()); return;
            case IAssetLinkGetter al: Quote(sb, al.GivenPath ?? ""); return;
            case ICellGridGetter g: sb.Append($"CellGrid{{Point={g.Point}, LandFlags={Overrides.LandFlagsText(g)}}}"); return;
            case Type type: sb.Append(type.Name); return;
        }
        if (Overrides.TryBlob(v, out var bytes)) { sb.Append("0x").Append(Convert.ToHexString(bytes)); return; }
        var t = v.GetType();
        if (v is IEnumerable e && depth <= DeepCompare.MaxDepth)
        {
            sb.Append('[');
            bool first = true;
            foreach (var x in e) { if (!first) sb.Append("; "); first = false; Put(sb, x, depth + 1); }
            sb.Append(']');
            return;
        }
        var ps = Walk.Properties(t);
        var fs = Walk.Fields(t);
        if (t.IsValueType && t.Namespace?.StartsWith("Noggog", StringComparison.Ordinal) == true)
        {
            // points, ranges and percents: some print rounded (0.501 and 0.504 are both "50%"), so their stored values are written
            var stored = t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            if (stored.Length != 1) sb.Append(t.Name).Append('{');
            for (int i = 0; i < stored.Length; i++)
            {
                if (stored.Length > 1) sb.Append(i > 0 ? ", " : "").Append(stored[i].Name.Split('<', '>') is [_, var n, _] ? n : stored[i].Name.TrimStart('_')).Append('=');
                Put(sb, stored[i].GetValue(v), depth + 1);
            }
            if (stored.Length != 1) sb.Append('}');
            return;
        }
        if (v is DateTime or DateTimeOffset or TimeOnly or DateOnly) { sb.Append(((IFormattable)v).ToString("O", CultureInfo.InvariantCulture)); return; }
        if (t.IsValueType || depth > DeepCompare.MaxDepth || ps.Length + fs.Length == 0) { sb.Append(v); return; }
        sb.Append(t.Name.Replace("BinaryOverlay", "")).Append('{');
        bool any = false;
        foreach (var (name, x) in ps.Select(p => (p.Name, Misread.Get(p, v))).Concat(fs.Select(f => (f.Name, f.GetValue(v)))))
        {
            if (x is null) continue;
            if (any) sb.Append(", ");
            any = true;
            sb.Append(name).Append('=');
            Put(sb, x, depth + 1);
        }
        sb.Append('}');
    }

    static void Quote(StringBuilder sb, string s) => sb.Append('"').Append(s.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');

    /// <summary>One of Mutagen's lists; not a pair of male and female values, which can be counted off too.</summary>
    static bool IsList(object v) => v is IEnumerable && !Overrides.TryBlob(v, out _) && v.GetType().GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IReadOnlyList<>));

    /// <summary>The entries of a list that was empty (added) or becomes empty (removed); null for anything else.</summary>
    public static (string Kind, List<object?> Entries)? Entries(object? was, object? now)
    {
        static List<object?>? List(object? v) => v != null && IsList(v) ? [.. ((IEnumerable)v).Cast<object?>()] : null;
        var (a, b) = (List(was), List(now));
        if (a?.Count > 0 && (now is null || b?.Count == 0)) return ("removed", a);
        if (b?.Count > 0 && (was is null || a?.Count == 0)) return ("added", b);
        return null;
    }

    /// <summary>Whether an entry names this record: it is a link to it, or one of its own links is (or one of its item's).</summary>
    public static bool Names(object? entry, FormKey fk, int depth = 0)
    {
        if (entry is IFormLinkGetter fl) return fl.FormKey == fk;
        if (entry is null or string or IEnumerable || entry.GetType().IsValueType || depth > 1) return false;
        return Walk.Properties(entry.GetType()).Any(p => Names(p.GetValue(entry), fk, depth + 1));
    }
}
