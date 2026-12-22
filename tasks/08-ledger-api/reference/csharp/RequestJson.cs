using System.Text.Json;

namespace App;

/// <summary>
/// Reads the members of a request body. A body that is not one JSON object has no members, so every
/// member reads as missing and fails its own check (R14 promises well-formed bodies; this only keeps the
/// program alive when one is not).
/// </summary>
internal static class RequestJson
{
    // A body is at most 4 096 bytes, so nesting can reach about 2 000 levels; the default depth of 64 would reject a
    // valid body, and R19 must decide its reply by its order.
    private static readonly JsonDocumentOptions Options = new() { MaxDepth = 4096 };

    public static JsonDocument? TryParse(byte[] body)
    {
        try
        {
            JsonDocument doc = JsonDocument.Parse(body, Options);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                return doc;
            }
            doc.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static JsonElement? Member(JsonDocument? doc, string name)
    {
        if (doc is not null && doc.RootElement.TryGetProperty(name, out JsonElement value))
        {
            return value;
        }
        return null;
    }

    /// <summary>
    /// The characters of a value that is a JSON string; null for any other value, and for a string that cannot
    /// be decoded (a lone surrogate escape such as "\ud800"): that is no money value and the id of no account.
    /// </summary>
    public static string? TextOf(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.String } element)
        {
            return null;
        }
        try
        {
            return element.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public static string? StringMember(JsonDocument? doc, string name) => TextOf(Member(doc, name));

    /// <summary>
    /// Whether `from` and `to` are equal for R18 same-account: both are JSON strings with the same characters.
    /// A value that is not a (decodable) string equals no other value.
    /// </summary>
    public static bool SameValue(JsonElement? a, JsonElement? b)
    {
        string? left = TextOf(a);
        string? right = TextOf(b);
        return left is not null && right is not null && string.Equals(left, right, StringComparison.Ordinal);
    }
}
