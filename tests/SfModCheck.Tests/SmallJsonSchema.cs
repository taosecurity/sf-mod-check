// A small JSON Schema checker for the tests (0.36.0), so that commands --json is tested against its real schema without
// another package. It knows only the keywords command-list.schema.json uses, and stops at any other, so a schema that
// gains one can't pass unread.
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SfModCheck.Tests;

sealed class SmallJsonSchema(JsonElement root)
{
    static readonly HashSet<string> Known =
    [
        "$schema", "$id", "$defs", "title", "description", "$ref", "type", "const", "enum", "pattern", "minLength", "maxLength", "minimum", "maximum",
        "items", "contains", "minItems", "maxItems", "uniqueItems", "required", "properties", "additionalProperties", "unevaluatedProperties",
        "allOf", "anyOf", "not", "if", "then", "else",
    ];

    /// <summary>Every way the value breaks the schema, each with its place; empty when it passes.</summary>
    public List<string> Problems(JsonElement value) => Check(root, value, "$").Problems;

    /// <summary>The problems of v under schema s, and the names of v's properties that s has a say about (for
    /// unevaluatedProperties).</summary>
    (List<string> Problems, HashSet<string> Seen) Check(JsonElement s, JsonElement v, string at)
    {
        var bad = new List<string>();
        var seen = new HashSet<string>();
        if (s.ValueKind == JsonValueKind.True) return (bad, seen);
        if (s.ValueKind == JsonValueKind.False) return ([$"{at}: not allowed here"], seen);
        foreach (var k in s.EnumerateObject())
            if (!Known.Contains(k.Name)) throw new NotSupportedException($"the schema uses {k.Name}, which SmallJsonSchema doesn't know");

        void Need(bool ok, string why) { if (!ok) bad.Add($"{at}: {why}"); }
        void Also(JsonElement sub) { var (p, n) = Check(sub, v, at); bad.AddRange(p); if (p.Count == 0) seen.UnionWith(n); }
        bool Fits(JsonElement sub) => Check(sub, v, at).Problems.Count == 0;

        if (s.TryGetProperty("$ref", out var r)) Also(Resolve(r.GetString()!));
        if (s.TryGetProperty("allOf", out var all)) foreach (var sub in all.EnumerateArray()) Also(sub);
        if (s.TryGetProperty("anyOf", out var any)) Need(any.EnumerateArray().Any(Fits), "fits none of anyOf");
        if (s.TryGetProperty("not", out var not)) Need(!Fits(not), "is what the schema rules out");
        if (s.TryGetProperty("if", out var cond) && s.TryGetProperty(Fits(cond) ? "then" : "else", out var branch)) Also(branch);
        if (s.TryGetProperty("type", out var type)) Need(IsType(v, type.GetString()!), $"is {v.ValueKind}, not {type}");
        if (s.TryGetProperty("const", out var c)) Need(JsonElement.DeepEquals(c, v), $"is {v}, not {c}");
        if (s.TryGetProperty("enum", out var e)) Need(e.EnumerateArray().Any(x => JsonElement.DeepEquals(x, v)), $"{v} is none of {e}");

        if (v.ValueKind == JsonValueKind.String)
        {
            var text = v.GetString()!;
            if (s.TryGetProperty("pattern", out var p)) Need(Regex.IsMatch(text, p.GetString()!, RegexOptions.ECMAScript), $"\"{text}\" doesn't match {p}");
            if (s.TryGetProperty("minLength", out var min)) Need(text.Length >= min.GetInt32(), "is too short");
            if (s.TryGetProperty("maxLength", out var max)) Need(text.Length <= max.GetInt32(), "is too long");
        }
        if (v.ValueKind == JsonValueKind.Number)
        {
            if (s.TryGetProperty("minimum", out var min)) Need(v.GetDouble() >= min.GetDouble(), $"is under {min}");
            if (s.TryGetProperty("maximum", out var max)) Need(v.GetDouble() <= max.GetDouble(), $"is over {max}");
        }
        if (v.ValueKind == JsonValueKind.Array)
        {
            var items = v.EnumerateArray().ToList();
            if (s.TryGetProperty("minItems", out var min)) Need(items.Count >= min.GetInt32(), "has too few items");
            if (s.TryGetProperty("maxItems", out var max)) Need(items.Count <= max.GetInt32(), "has too many items");
            if (s.TryGetProperty("uniqueItems", out var u) && u.GetBoolean())
                Need(!items.Where((x, i) => items.Take(i).Any(y => JsonElement.DeepEquals(x, y))).Any(), "holds an item twice");
            if (s.TryGetProperty("contains", out var has)) Need(items.Any(x => Check(has, x, at).Problems.Count == 0), "lacks an item it needs");
            if (s.TryGetProperty("items", out var each))
                for (int i = 0; i < items.Count; i++) bad.AddRange(Check(each, items[i], $"{at}[{i}]").Problems);
        }
        if (v.ValueKind == JsonValueKind.Object)
        {
            if (s.TryGetProperty("required", out var req))
                foreach (var n in req.EnumerateArray()) Need(v.TryGetProperty(n.GetString()!, out _), $"has no {n}");
            if (s.TryGetProperty("properties", out var props))
                foreach (var p in props.EnumerateObject())
                    if (v.TryGetProperty(p.Name, out var x)) { seen.Add(p.Name); bad.AddRange(Check(p.Value, x, $"{at}.{p.Name}").Problems); }
            foreach (var word in (string[])["additionalProperties", "unevaluatedProperties"])
            {
                if (!s.TryGetProperty(word, out var rest)) continue;
                if (rest.ValueKind != JsonValueKind.False) throw new NotSupportedException($"SmallJsonSchema knows {word} only as false");
                foreach (var p in v.EnumerateObject()) Need(seen.Contains(p.Name), $"has an unknown field {p.Name}");
            }
        }
        return (bad, seen);
    }

    JsonElement Resolve(string reference)
    {
        if (!reference.StartsWith("#/")) throw new NotSupportedException($"SmallJsonSchema can't follow {reference}");
        return reference[2..].Split('/').Aggregate(root, (e, name) => e.GetProperty(name));
    }

    static bool IsType(JsonElement v, string type) => type switch
    {
        "object" => v.ValueKind == JsonValueKind.Object,
        "array" => v.ValueKind == JsonValueKind.Array,
        "string" => v.ValueKind == JsonValueKind.String,
        "boolean" => v.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "number" => v.ValueKind == JsonValueKind.Number,
        "integer" => v.ValueKind == JsonValueKind.Number && v.GetDouble() % 1 == 0,
        _ => throw new NotSupportedException($"SmallJsonSchema doesn't know the type {type}"),
    };
}
