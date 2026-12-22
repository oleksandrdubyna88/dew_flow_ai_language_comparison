namespace App;

/// <summary>The integer text grammar of the spec (R18), read from bytes.</summary>
internal static class IntegerText
{
    private const long MaxLifetimeMs = long.MaxValue / 4;

    /// <summary>True when the bytes are integer text; the number is then in value.</summary>
    public static bool TryParse(ReadOnlySpan<byte> text, out long value)
    {
        value = 0;
        if (text.Length == 1 && text[0] == (byte)'0')
        {
            return true;
        }

        bool negative = text.Length > 0 && text[0] == (byte)'-';
        ReadOnlySpan<byte> digits = negative ? text[1..] : text;
        if (digits.Length == 0 || digits.Length > 19 || digits[0] < (byte)'1' || digits[0] > (byte)'9')
        {
            return false;
        }

        if (!TryAccumulate(digits, out ulong magnitude))
        {
            return false;
        }

        return TryApplySign(magnitude, negative, out value);
    }

    /// <summary>A lifetime: a positive integer in the given unit, as milliseconds, clamped to a safe maximum.</summary>
    public static bool TryParseLifetimeMs(ReadOnlySpan<byte> text, long unitMs, out long milliseconds)
    {
        milliseconds = 0;
        if (!TryParse(text, out long amount) || amount <= 0)
        {
            return false;
        }

        milliseconds = amount > MaxLifetimeMs / unitMs ? MaxLifetimeMs : amount * unitMs;
        return true;
    }

    /// <summary>The decimal text of a number, as ASCII bytes.</summary>
    public static byte[] Format(long number)
    {
        Span<byte> scratch = stackalloc byte[24];
        System.Buffers.Text.Utf8Formatter.TryFormat(number, scratch, out int written);
        return scratch[..written].ToArray();
    }

    private static bool TryAccumulate(ReadOnlySpan<byte> digits, out ulong magnitude)
    {
        magnitude = 0;
        foreach (byte b in digits)
        {
            if (b < (byte)'0' || b > (byte)'9')
            {
                return false;
            }

            magnitude = (magnitude * 10) + (ulong)(b - (byte)'0');
        }

        return true;
    }

    private static bool TryApplySign(ulong magnitude, bool negative, out long value)
    {
        value = 0;
        ulong limit = negative ? 9223372036854775808UL : long.MaxValue;
        if (magnitude > limit)
        {
            return false;
        }

        value = negative ? unchecked((long)(0UL - magnitude)) : (long)magnitude;
        return true;
    }
}
