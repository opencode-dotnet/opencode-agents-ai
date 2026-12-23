using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OpenCode.Agents.AI.Answers;

/// <summary>
/// Checks an answer against a JSON Schema with the words that .NET and Microsoft Agent Framework write. A schema with any other word is refused,
/// because nobody would check it: OpenCode checks a tool's input too, but nothing of it when the schema has a word that OpenCode does not know.
/// </summary>
internal sealed class AnswerSchema
{
    /// <summary>.NET reads 64 levels of JSON, and one level takes at most four steps here. A reference that only leads back to itself ends here, too.</summary>
    private const int Deepest = 4 * 64;
    private static readonly TimeSpan PatternLimit = TimeSpan.FromSeconds(1);

    /// <summary>The words that <see cref="Problem"/> checks, and those that only describe.</summary>
    private static readonly HashSet<string> Simple =
    [
        with(StringComparer.Ordinal), "type", "enum", "const", "required", "format", "contentEncoding", "minLength", "maxLength",
        "minItems", "maxItems", "$schema", "$comment", "title", "description", "default", "examples",
    ];

    /// <exception cref="InvalidOperationException">The schema has something that this class does not check.</exception>
    public AnswerSchema(JsonElement schema)
    {
        Json = WithReferences(schema);
        Inspect(Json);
    }

    /// <summary>The schema for the model.</summary>
    public JsonElement Json { get; }

    /// <summary>What is wrong with the answer, each with its place, or nothing.</summary>
    public IEnumerable<string> Check(JsonElement answer) => Check(Json, answer, "", 0);

    /// <summary>
    /// The framework puts the schema of everything that is no object into the field <c>data</c> of one. The references of a type that contains
    /// itself still begin where that schema began, unless a newer version has corrected them. This can go when
    /// https://github.com/microsoft/agent-framework/issues/10858 is fixed in the oldest version that this package supports.
    /// </summary>
    private static JsonElement WithReferences(JsonElement schema)
    {
        const string reference = "\"$ref\":\"#";
        const string wrapped = reference + "/properties/data";
        var isWrapped = schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("properties", out var fields) && fields.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("$schema", out _);
        if (!isWrapped || JsonObject.Create(schema)!.ToJsonString() is not { } text || text.Contains(wrapped, StringComparison.Ordinal)) { return schema; } // It is an object.
        return JsonElement.Parse(string.Join(wrapped, text.Split([reference], StringSplitOptions.None)));
    }

    private void Inspect(JsonElement schema)
    {
        if (schema.ValueKind is JsonValueKind.True or JsonValueKind.False) { return; }
        foreach (var word in schema.EnumerateObject())
        {
            switch (word.Name)
            {
                case "properties" or "$defs": foreach (var inner in word.Value.EnumerateObject()) { Inspect(inner.Value); } break;
                case "anyOf":
                    // Without names, two of these would both be tried on each level of a value, which takes for ever. .NET cannot read such a type either.
                    if (word.Value.EnumerateArray().Count(form => form.ValueKind == JsonValueKind.Object && form.TryGetProperty("properties", out _) && Name(form) is null) > 1) { throw Unknown("anyOf with several forms without a name"); }
                    foreach (var inner in word.Value.EnumerateArray()) { Inspect(inner); }
                    break;
                case "items" or "additionalProperties" or "not": Inspect(word.Value); break;
                case "$ref": _ = Follow(word.Value.GetString()!); break; // A reference is a text.
                case "pattern": _ = new Regex(word.Value.GetString()!, RegexOptions.None, PatternLimit); break; // As above. An error names the pattern.
                case "minimum" or "maximum" or "exclusiveMinimum" or "exclusiveMaximum": if (Number(word.Value) is null) { throw Unknown($"{word.Name} {word.Value.GetRawText()}"); } break;
                default: if (!Simple.Contains(word.Name)) { throw Unknown(word.Name); } break;
            }
        }
    }

    private IEnumerable<string> Check(JsonElement schema, JsonElement value, string path, int depth)
    {
        if (schema.ValueKind == JsonValueKind.True) { return []; }
        var place = path.Length == 0 ? "the answer" : path;
        if (schema.ValueKind == JsonValueKind.False || depth > Deepest) { return [$"{place} is not allowed"]; }
        return schema.EnumerateObject().SelectMany(word => Problem(word, value, depth) is { } problem ? [$"{place} {problem}"] : Inner(word, schema, value, path, depth + 1));
    }

    private IEnumerable<string> Inner(JsonProperty word, JsonElement schema, JsonElement value, string path, int depth) => (word.Name, value.ValueKind) switch
    {
        ("$ref", _) => Check(Follow(word.Value.GetString()!), value, path, depth), // It was followed before.
        ("anyOf", _) when Named(word.Value, value) is { } form => Check(form, value, path, depth),
        ("items", JsonValueKind.Array) => value.EnumerateArray().SelectMany((item, index) => Check(word.Value, item, $"{path}[{index.ToString(CultureInfo.InvariantCulture)}]", depth)),
        ("required", JsonValueKind.Object) => word.Value.EnumerateArray().Select(name => name.GetString()!).Where(name => !value.TryGetProperty(name, out _)).Select(name => $"{Join(path, name)} is missing"), // A name is a text.
        ("properties", JsonValueKind.Object) => value.EnumerateObject().SelectMany(item => word.Value.TryGetProperty(item.Name, out var inner) ? Check(inner, item.Value, Join(path, item.Name), depth) : []),
        ("additionalProperties", JsonValueKind.Object) => value.EnumerateObject()
            .Where(item => !schema.TryGetProperty("properties", out var known) || !known.TryGetProperty(item.Name, out _))
            .SelectMany(item => Check(word.Value, item.Value, Join(path, item.Name), depth)),
        _ => [],
    };

    private string? Problem(JsonProperty word, JsonElement value, int depth)
    {
        var limit = word.Value;
        var fits = (word.Name, value.ValueKind) switch
        {
            ("type", _) => limit.ValueKind == JsonValueKind.Array ? limit.EnumerateArray().Any(type => IsType(type, value)) : IsType(limit, value),
            ("enum", _) => limit.EnumerateArray().Any(item => JsonElement.DeepEquals(item, value)),
            ("const", _) => JsonElement.DeepEquals(limit, value),
            ("not", _) => Check(limit, value, "", depth + 1).Any(),
            ("anyOf", _) => Named(limit, value) is not null || limit.EnumerateArray().Any(form => (Name(form) is null || value.ValueKind != JsonValueKind.Object) && !Check(form, value, "", depth + 1).Any()),
            ("minimum", JsonValueKind.Number) => Compare(value, limit) >= 0,
            ("maximum", JsonValueKind.Number) => Compare(value, limit) <= 0,
            ("exclusiveMinimum", JsonValueKind.Number) => Compare(value, limit) > 0,
            ("exclusiveMaximum", JsonValueKind.Number) => Compare(value, limit) < 0,
            ("minItems", JsonValueKind.Array) => value.GetArrayLength() >= limit.GetInt64(),
            ("maxItems", JsonValueKind.Array) => value.GetArrayLength() <= limit.GetInt64(),
            ("minLength", JsonValueKind.String) => value.GetString()!.Length >= limit.GetInt64(), // It is a text, here and below.
            ("maxLength", JsonValueKind.String) => value.GetString()!.Length <= limit.GetInt64(),
            ("pattern", JsonValueKind.String) => Matches(value.GetString()!, limit.GetString()!),
            ("format", JsonValueKind.String) => HasFormat(value, limit.GetString()),
            ("$comment", JsonValueKind.String) => IsReadable(value, limit.GetString()),
            ("contentEncoding", JsonValueKind.String) => limit.GetString() != "base64" || value.TryGetBytesFromBase64(out _),
            _ => true,
        };
        if (fits) { return null; }
        var names = word.Name == "anyOf" ? string.Join(" or ", limit.EnumerateArray().Select(Name).Where(name => name is not null).Select(name => $"\"{name?.Key}\": {name?.Value.GetRawText()}")) : "";
        return names.Length != 0 ? $"has to begin with {names}" : $"does not fit \"{word.Name}\": {limit.GetRawText()}";
    }

    /// <summary>The name of a form of a polymorphic type, such as <c>"$type": "cat"</c>.</summary>
    private static KeyValuePair<string, JsonElement>? Name(JsonElement form)
    {
        if (form.ValueKind != JsonValueKind.Object || !form.TryGetProperty("properties", out var fields)) { return null; }
        foreach (var field in fields.EnumerateObject()) { if (field.Value.ValueKind == JsonValueKind.Object && field.Value.TryGetProperty("const", out var name)) { return new(field.Name, name); } }
        return null;
    }

    /// <summary>The form that the value names. .NET reads the name only as the first property.</summary>
    private static JsonElement? Named(JsonElement forms, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().FirstOrDefault() is not { Value.ValueKind: not JsonValueKind.Undefined } first) { return null; }
        foreach (var form in forms.EnumerateArray()) { if (Name(form) is { } name && name.Key == first.Name && JsonElement.DeepEquals(name.Value, first.Value)) { return form; } }
        return null;
    }

    /// <summary>For <c>[Range(typeof(decimal), "1", "2")]</c>, .NET writes the limits as texts.</summary>
    private static double? Number(JsonElement limit) =>
        double.TryParse(limit.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>A <c>double</c> cannot tell large whole numbers apart, and a <c>decimal</c> does not hold every <c>double</c>.</summary>
    private static int Compare(JsonElement value, JsonElement limit) =>
        value.TryGetDecimal(out var exact) && decimal.TryParse(limit.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var other) ? exact.CompareTo(other) : value.GetDouble().CompareTo(Number(limit));

    /// <summary>.NET reads no whole number from <c>1.0</c>.</summary>
    private static bool IsType(JsonElement type, JsonElement value) => (type.GetString(), value.ValueKind) is
        ("object", JsonValueKind.Object) or ("array", JsonValueKind.Array) or ("string", JsonValueKind.String) or ("null", JsonValueKind.Null) or ("number", JsonValueKind.Number)
        or ("boolean", JsonValueKind.True or JsonValueKind.False) || (type.GetString() == "integer" && value.ValueKind == JsonValueKind.Number && value.GetRawText().All(digit => digit is '-' or (>= '0' and <= '9')));

    private static bool Matches(string text, string pattern)
    {
        try { return Regex.IsMatch(text, pattern, RegexOptions.None, PatternLimit); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    /// <summary>The patterns that .NET writes for these two let <c>00:90:00</c> and <c>99999999999.1</c> through, and .NET cannot read them.</summary>
    private static bool IsReadable(JsonElement value, string? comment) => comment switch
    {
        "Represents a System.TimeSpan value." => TimeSpan.TryParseExact(value.GetString(), "c", CultureInfo.InvariantCulture, out _),
        "Represents a version string." => Version.TryParse(value.GetString(), out _),
        _ => true,
    };

    /// <summary>As .NET reads the types for which it writes these. Another format is not checked.</summary>
    private static bool HasFormat(JsonElement value, string? format) => format switch
    {
        "date-time" => value.TryGetDateTimeOffset(out _),
        "date" => DateTime.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
        "time" => TimeSpan.TryParseExact(value.GetString(), "c", CultureInfo.InvariantCulture, out var time) && time >= TimeSpan.Zero && time < TimeSpan.FromDays(1),
        "uuid" => value.TryGetGuid(out _),
        "uri" => Uri.TryCreate(value.GetString(), UriKind.RelativeOrAbsolute, out _),
        _ => true,
    };

    /// <summary>A reference is a path from the schema's root, such as <c>#/properties/child</c> or <c>#/anyOf/0</c>.</summary>
    private JsonElement Follow(string reference)
    {
        var target = Json;
        foreach (var part in reference.Split('/').Skip(1).Select(Uri.UnescapeDataString))
        {
            if (target.ValueKind == JsonValueKind.Object && target.TryGetProperty(part, out var inner)) { target = inner; }
            else if (target.ValueKind == JsonValueKind.Array && int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < target.GetArrayLength()) { target = target[index]; }
            else { throw Unknown($"$ref {reference}"); }
        }

        return reference is ['#', ..] ? target : throw Unknown($"$ref {reference}");
    }

    private static string Join(string path, string name) => path.Length == 0 ? name : $"{path}.{name}";

    private static InvalidOperationException Unknown(string word) => new($"The schema of the answer uses '{word}', which this package cannot check. Nothing was sent.");
}
