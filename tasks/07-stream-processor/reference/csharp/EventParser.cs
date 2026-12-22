namespace App;

// The fields of one input event, reused for every line so that parsing allocates nothing.
internal sealed class ParsedEvent
{
    public const int MaxKeyLength = 64;

    public char[] KeyChars { get; } = new char[MaxKeyLength];
    public int KeyLength { get; set; }
    public long Ts { get; set; }
    public long Value { get; set; }

    public ReadOnlySpan<char> Key => KeyChars.AsSpan(0, KeyLength);
}

// A small hand-written reader for the one line shape of R7: an object with the members
// key, ts and value in any order, JSON whitespace between tokens, no escapes in the key.
// A line that does not fit the shape is rejected (R18: such input is never tested).
internal ref struct EventParser
{
    private readonly ReadOnlySpan<byte> _line;
    private int _pos;

    private EventParser(ReadOnlySpan<byte> line)
    {
        _line = line;
        _pos = 0;
    }

    public static bool TryParse(ReadOnlySpan<byte> line, ParsedEvent target)
    {
        var parser = new EventParser(line);
        return parser.ReadObject(target);
    }

    private bool ReadObject(ParsedEvent target)
    {
        var seen = 0;
        if (!Expect((byte)'{')) return false;
        while (true)
        {
            var member = ReadMember(target);
            if (member == 0 || (seen & member) != 0) return false;
            seen |= member;
            SkipSpace();
            if (Peek() == (byte)',') { _pos++; continue; }
            break;
        }
        return Expect((byte)'}') && seen == 7 && OnlySpaceLeft();
    }

    // Reads `"name" : value`; returns the bit of the member (1 key, 2 ts, 4 value) or 0 on failure.
    private int ReadMember(ParsedEvent target)
    {
        if (!ReadName(out var name) || !Expect((byte)':')) return 0;
        if (name.SequenceEqual("key"u8)) return ReadKey(target) ? 1 : 0;
        if (name.SequenceEqual("ts"u8)) return ReadInteger(out var ts) ? Store(target, ts, true) : 0;
        if (name.SequenceEqual("value"u8)) return ReadInteger(out var value) ? Store(target, value, false) : 0;
        return 0;
    }

    private static int Store(ParsedEvent target, long number, bool isTs)
    {
        if (isTs) target.Ts = number;
        else target.Value = number;
        return isTs ? 2 : 4;
    }

    private bool ReadName(out ReadOnlySpan<byte> name)
    {
        name = default;
        if (!Expect((byte)'"')) return false;
        var start = _pos;
        while (_pos < _line.Length && _line[_pos] != (byte)'"') _pos++;
        if (_pos >= _line.Length) return false;
        name = _line.Slice(start, _pos - start);
        _pos++;
        return true;
    }

    private bool ReadKey(ParsedEvent target)
    {
        if (!Expect((byte)'"')) return false;
        var length = 0;
        while (_pos < _line.Length && _line[_pos] != (byte)'"')
        {
            if (length == ParsedEvent.MaxKeyLength || !IsKeyByte(_line[_pos])) return false;
            target.KeyChars[length++] = (char)_line[_pos++];
        }
        if (_pos >= _line.Length || length == 0) return false;
        _pos++;
        target.KeyLength = length;
        return true;
    }

    private static bool IsKeyByte(byte b) =>
        b is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z' or >= (byte)'0' and <= (byte)'9'
            or (byte)'_' or (byte)'-' or (byte)'.';

    // Reads an optionally negative decimal integer of the full 64-bit range. The digits are
    // collected as a negative number so that -2^63 needs no special case.
    private bool ReadInteger(out long result)
    {
        result = 0;
        SkipSpace();
        var negative = Peek() == (byte)'-';
        if (negative) _pos++;
        var digits = 0;
        long acc = 0;
        while (_pos < _line.Length && _line[_pos] is >= (byte)'0' and <= (byte)'9')
        {
            var digit = _line[_pos++] - (byte)'0';
            if (acc < (long.MinValue + digit) / 10) return false; // would pass -2^63
            acc = acc * 10 - digit;
            digits++;
        }
        if (digits == 0) return false;
        if (!negative && acc == long.MinValue) return false;
        result = negative ? acc : -acc;
        return true;
    }

    private bool Expect(byte b)
    {
        SkipSpace();
        if (Peek() != b) return false;
        _pos++;
        return true;
    }

    private int Peek() => _pos < _line.Length ? _line[_pos] : -1;

    private void SkipSpace()
    {
        while (_pos < _line.Length && _line[_pos] is (byte)' ' or (byte)'\t' or (byte)'\r') _pos++;
    }

    private bool OnlySpaceLeft()
    {
        SkipSpace();
        return _pos == _line.Length;
    }
}
