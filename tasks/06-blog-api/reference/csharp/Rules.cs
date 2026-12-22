using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace App;

/// <summary>A member of a request object: absent, or present with some JSON value.</summary>
readonly record struct Field(bool Present, JsonElement Value)
{
    /// <summary>The string value, or null when the member is absent, null or not a JSON string.</summary>
    public string? AsString() => Present && Value.ValueKind == JsonValueKind.String ? Value.GetString() : null;
}

static class Members
{
    /// <summary>The object under <paramref name="wrapper"/> in the request body, or null when there is none.</summary>
    public static JsonElement? Inner(JsonDocument? body, string wrapper)
    {
        if (body is null || body.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        if (!body.RootElement.TryGetProperty(wrapper, out var inner) || inner.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        return inner;
    }

    public static Field Get(JsonElement? obj, string name)
    {
        if (obj is { } o && o.TryGetProperty(name, out var value))
        {
            return new Field(true, value);
        }
        return new Field(false, default);
    }
}

/// <summary>The rules of R2, R4, R10 and R13 for single values. Lengths count Unicode code points.</summary>
static class Rules
{
    public static int Length(string s)
    {
        var count = 0;
        foreach (var _ in s.EnumerateRunes())
        {
            count++;
        }
        return count;
    }

    public static bool IsAsciiLetterOrDigit(char c) =>
        c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9';

    static bool IsWordChar(char c) => IsAsciiLetterOrDigit(c) || c == '_';

    static bool IsTagChar(char c) => IsWordChar(c) || c == '-';

    static bool InRange(string s, int min, int max)
    {
        var n = Length(s);
        return n >= min && n <= max;
    }

    public static bool Username([NotNullWhen(true)] string? s) =>
        s is not null && s.Length >= 1 && s.Length <= 32 && s.All(IsWordChar);

    public static bool Email([NotNullWhen(true)] string? s)
    {
        if (s is null || !InRange(s, 3, 254))
        {
            return false;
        }
        var at = s.IndexOf('@');
        return at > 0 && at < s.Length - 1 && s.IndexOf('@', at + 1) < 0;
    }

    public static bool Password([NotNullWhen(true)] string? s) => s is not null && InRange(s, 8, 72);

    public static bool Title([NotNullWhen(true)] string? s) =>
        s is not null && InRange(s, 1, 120) && s.Any(IsAsciiLetterOrDigit);

    public static bool Description([NotNullWhen(true)] string? s) => s is not null && InRange(s, 1, 500);

    public static bool ArticleBody([NotNullWhen(true)] string? s) => s is not null && InRange(s, 1, 10_000);

    public static bool CommentBody([NotNullWhen(true)] string? s) => s is not null && InRange(s, 1, 2_000);

    public static bool Tag([NotNullWhen(true)] string? s) =>
        s is not null && s.Length >= 1 && s.Length <= 32 && s.All(IsTagChar);

    /// <summary>
    /// Reads a tagList field. An absent field is an empty list (R12); the result is null when the
    /// field is not an array of 0 to 10 valid tags. Repeated tags keep their first position.
    /// </summary>
    public static List<string>? TagList(Field field)
    {
        if (!field.Present)
        {
            return [];
        }
        if (field.Value.ValueKind != JsonValueKind.Array || field.Value.GetArrayLength() > 10)
        {
            return null;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var tags = new List<string>();
        foreach (var item in field.Value.EnumerateArray())
        {
            var tag = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (!Tag(tag))
            {
                return null;
            }
            if (seen.Add(tag))
            {
                tags.Add(tag);
            }
        }
        return tags;
    }
}
