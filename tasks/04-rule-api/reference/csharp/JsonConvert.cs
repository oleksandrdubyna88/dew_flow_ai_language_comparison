using System.Globalization;
using System.Text.Json;

namespace App;

// 3.6: conversion of a JSON value to the type of a property or parameter.
// The grammars of R26 and R27 are checked by hand on the text before any parse; no culture is used anywhere.
static class JsonConvert
{
    public static object? ToType(JsonElement value, TypeSpec type)
    {
        if (value.ValueKind == JsonValueKind.Null)
            return type.Nullable ? null : throw RuleFailure.Argument();
        return type.Kind switch
        {
            Kind.Integer => ToInteger(value),
            Kind.Decimal => ToDecimal(value),
            Kind.Text => ToText(value),
            Kind.Boolean => ToBoolean(value),
            _ => throw RuleFailure.Argument(),
        };
    }

    static long ToInteger(JsonElement value)
    {
        string text = value.ValueKind switch
        {
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.String => ReadString(value),
            _ => throw RuleFailure.Argument(),
        };
        // a number with a fraction part (or an exponent) is outside the grammar too
        if (!IsIntegerGrammar(text)) throw RuleFailure.Argument();
        if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long result))
            throw RuleFailure.Argument();
        return result;
    }

    static decimal ToDecimal(JsonElement value)
    {
        string text = value.ValueKind switch
        {
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.String => ReadString(value),
            _ => throw RuleFailure.Argument(),
        };
        if (!IsDecimalGrammar(text)) throw RuleFailure.Argument();
        if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out decimal result))
            throw RuleFailure.Argument();
        if (FractionDigits(result) > 4) throw RuleFailure.Argument();
        return result;
    }

    static string ToText(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) throw RuleFailure.Argument();
        return ReadString(value);
    }

    static bool ToBoolean(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw RuleFailure.Argument(),
    };

    // A string with an unpaired surrogate escape cannot be read as text; it cannot be converted.
    static string ReadString(JsonElement value)
    {
        try
        {
            return value.GetString() ?? throw RuleFailure.Argument();
        }
        catch (InvalidOperationException)
        {
            throw RuleFailure.Argument();
        }
    }

    // optional '-', then one or more of 0-9, nothing else
    public static bool IsIntegerGrammar(string s)
    {
        int i = s.Length > 0 && s[0] == '-' ? 1 : 0;
        return AllDigits(s, i, s.Length);
    }

    // optional '-', digits, optionally '.' and one or more digits, nothing else
    public static bool IsDecimalGrammar(string s)
    {
        int start = s.Length > 0 && s[0] == '-' ? 1 : 0;
        int dot = s.IndexOf('.');
        if (dot < 0) return AllDigits(s, start, s.Length);
        return AllDigits(s, start, dot) && AllDigits(s, dot + 1, s.Length);
    }

    // true when s[from..to) holds at least one character and every one is an ASCII digit
    static bool AllDigits(string s, int from, int to)
    {
        if (to <= from) return false;
        for (int i = from; i < to; i++)
            if (s[i] < '0' || s[i] > '9') return false;
        return true;
    }

    // number of fraction digits once trailing zeros are ignored
    static int FractionDigits(decimal d)
    {
        d /= 1.0000000000000000000000000000m;
        return (decimal.GetBits(d)[3] >> 16) & 0xFF;
    }
}
