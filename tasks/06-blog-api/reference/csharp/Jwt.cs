using System.Buffers.Text;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace App;

/// <summary>HS256 tokens built by hand from the standard library (R6, R7).</summary>
static class Jwt
{
    // Base64url of {"alg":"HS256","typ":"JWT"}, exactly as R6 writes it.
    const string HeaderPart = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9";

    static readonly byte[] Key = Encoding.UTF8.GetBytes(Settings.JwtSecret);

    public static string Issue(string username, long nowSeconds)
    {
        var exp = nowSeconds + Settings.TokenTtlSeconds;
        var payload = string.Create(CultureInfo.InvariantCulture,
            $"{{\"sub\":\"{username}\",\"iat\":{nowSeconds},\"exp\":{exp}}}");
        var payloadPart = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payload));
        return $"{HeaderPart}.{payloadPart}.{Sign(HeaderPart, payloadPart)}";
    }

    /// <summary>
    /// Checks a token by the rules of R7 and returns the username its <c>sub</c> names,
    /// or null when the token is invalid. Whether that user exists is the caller's check.
    /// </summary>
    public static string? Verify(string token, long nowSeconds)
    {
        var parts = token.Split('.');
        if (parts.Length != 3 || !parts.All(IsSegment))
        {
            return null;
        }
        if (!HeaderIsHs256(parts[0]) || !SignatureMatches(parts[0], parts[1], parts[2]))
        {
            return null;
        }
        return SubjectIfNotExpired(parts[1], nowSeconds);
    }

    static string Sign(string headerPart, string payloadPart)
    {
        var input = Encoding.ASCII.GetBytes(headerPart + "." + payloadPart);
        return Base64Url.EncodeToString(HMACSHA256.HashData(Key, input));
    }

    static bool IsSegment(string s) =>
        s.Length > 0 && s.All(c => Rules.IsAsciiLetterOrDigit(c) || c == '-' || c == '_');

    /// <summary>
    /// R7: the signature text must be the exact base64url encoding of the 32 HMAC bytes, so a text
    /// that only changes the unused trailing bits is rejected too.
    /// </summary>
    static bool SignatureMatches(string headerPart, string payloadPart, string signaturePart)
    {
        if (StrictDecode(signaturePart) is not { } given)
        {
            return false;
        }
        var expected = HMACSHA256.HashData(Key, Encoding.ASCII.GetBytes(headerPart + "." + payloadPart));
        return CryptographicOperations.FixedTimeEquals(expected, given);
    }

    /// <summary>
    /// Decodes a base64url part that must be the exact encoding of its bytes (R7). Returns null, never
    /// throws, for a length of 4k+1, a character outside the alphabet, or unused bits that are not zero.
    /// </summary>
    static byte[]? StrictDecode(string part)
    {
        if (part.Length % 4 == 1)
        {
            return null;
        }
        try
        {
            var bytes = Base64Url.DecodeFromChars(part);
            return string.Equals(Base64Url.EncodeToString(bytes), part, StringComparison.Ordinal) ? bytes : null;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    static JsonDocument? DecodeJson(string part)
    {
        var bytes = StrictDecode(part);
        if (bytes is null)
        {
            return null;
        }
        try
        {
            return JsonDocument.Parse(bytes);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static bool HeaderIsHs256(string part)
    {
        using var doc = DecodeJson(part);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return false;
        }
        var root = doc.RootElement;
        return root.TryGetProperty("alg", out var alg)
            && alg.ValueKind == JsonValueKind.String
            && alg.GetString() == "HS256";
    }

    static string? SubjectIfNotExpired(string part, long nowSeconds)
    {
        using var doc = DecodeJson(part);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        var root = doc.RootElement;
        if (!root.TryGetProperty("exp", out var exp) || !IsIntegerAfter(exp, nowSeconds))
        {
            return null;
        }
        if (!root.TryGetProperty("sub", out var sub) || sub.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        return sub.GetString();
    }

    /// <summary>
    /// R7: true for a JSON number written as decimal digits with an optional '-' (no fraction, no exponent)
    /// whose value is greater than <paramref name="nowSeconds"/>. Any size of integer is compared exactly.
    /// </summary>
    static bool IsIntegerAfter(JsonElement value, long nowSeconds)
    {
        if (value.ValueKind != JsonValueKind.Number)
        {
            return false;
        }
        var raw = value.GetRawText();
        if (!IsPlainInteger(raw))
        {
            return false;
        }
        var parsed = BigInteger.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var big);
        return parsed && big > nowSeconds;
    }

    static bool IsPlainInteger(string raw)
    {
        var digits = raw.StartsWith('-') ? raw[1..] : raw;
        return digits.Length > 0 && digits.All(char.IsAsciiDigit);
    }
}
