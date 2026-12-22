using System.Globalization;
using System.Text.RegularExpressions;

namespace App;

/// <summary>Money values (R2, R3, R6): whole hundredths in a long, written as "whole.cc".</summary>
internal static class Money
{
    // [0-9] and \z on purpose: \d would accept other scripts' digits and $ would accept a trailing newline.
    private static readonly Regex Grammar = new(
        @"^(?:0|[1-9][0-9]{0,14})\.[0-9]{2}\z",
        RegexOptions.CultureInvariant);

    public static bool TryParse(string? text, out long hundredths)
    {
        hundredths = 0;
        if (text is null || !Grammar.IsMatch(text))
        {
            return false;
        }
        string digits = text.Replace(".", "", StringComparison.Ordinal);
        return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out hundredths);
    }

    public static string Format(long hundredths)
    {
        long whole = hundredths / 100;
        long cents = hundredths % 100;
        return whole.ToString(CultureInfo.InvariantCulture)
            + "."
            + cents.ToString("D2", CultureInfo.InvariantCulture);
    }

    /// <summary>Half of one percent of the amount, rounded half up, on integers only (R6).</summary>
    public static long FeeOf(long amountHundredths)
    {
        // amount * 5 / 1000, half up: floor((amount * 5 + 500) / 1000). The largest amount * 5 is below 5e17.
        return (amountHundredths * 5 + 500) / 1000;
    }
}
