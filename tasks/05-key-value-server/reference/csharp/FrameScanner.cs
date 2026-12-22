namespace App;

internal enum ScanStatus
{
    Complete,
    Incomplete,
    Invalid,
}

/// <summary>
/// Reads one array frame of bulk strings (R8) from the start of a byte span without copying.
/// The positions of the elements are given back as (offset, length) pairs.
/// </summary>
internal static class FrameScanner
{
    private const int MaxElements = 1024;
    private const int MaxBulkLength = 64 * 1024 * 1024;
    private const int MaxDigits = 9;

    /// <summary>
    /// Scans one frame. When it is Complete, consumed is its size. When it is Incomplete, needed is the smallest
    /// total size the buffer must have to hold what is known so far (0 when that is not known yet).
    /// </summary>
    public static ScanStatus Scan(ReadOnlySpan<byte> data, List<(int Offset, int Length)> elements, out int consumed, out int needed)
    {
        consumed = 0;
        needed = 0;
        elements.Clear();
        if (data.Length == 0)
        {
            return ScanStatus.Incomplete;
        }

        if (data[0] != (byte)'*')
        {
            return ScanStatus.Invalid;
        }

        int position = 1;
        ScanStatus status = ReadNumber(data, ref position, out int count);
        if (status != ScanStatus.Complete)
        {
            return status;
        }

        if (count < 1 || count > MaxElements)
        {
            return ScanStatus.Invalid;
        }

        return ScanElements(data, position, count, elements, out consumed, out needed);
    }

    private static ScanStatus ScanElements(ReadOnlySpan<byte> data, int position, int count, List<(int Offset, int Length)> elements, out int consumed, out int needed)
    {
        consumed = 0;
        needed = 0;
        for (int i = 0; i < count; i++)
        {
            ScanStatus status = ScanBulk(data, ref position, elements, out needed);
            if (status != ScanStatus.Complete)
            {
                return status;
            }
        }

        consumed = position;
        return ScanStatus.Complete;
    }

    private static ScanStatus ScanBulk(ReadOnlySpan<byte> data, ref int position, List<(int Offset, int Length)> elements, out int needed)
    {
        needed = 0;
        if (position >= data.Length)
        {
            return ScanStatus.Incomplete;
        }

        if (data[position] != (byte)'$')
        {
            return ScanStatus.Invalid;
        }

        position++;
        ScanStatus status = ReadNumber(data, ref position, out int length);
        if (status != ScanStatus.Complete)
        {
            return status;
        }

        return ScanPayload(data, ref position, length, elements, out needed);
    }

    private static ScanStatus ScanPayload(ReadOnlySpan<byte> data, ref int position, int length, List<(int Offset, int Length)> elements, out int needed)
    {
        needed = 0;
        if (length > MaxBulkLength)
        {
            return ScanStatus.Invalid;
        }

        int end = position + length + 2;
        if (data.Length < end)
        {
            needed = end;
            return ScanStatus.Incomplete;
        }

        if (data[end - 2] != (byte)'\r' || data[end - 1] != (byte)'\n')
        {
            return ScanStatus.Invalid;
        }

        elements.Add((position, length));
        position = end;
        return ScanStatus.Complete;
    }

    /// <summary>Reads decimal digits and the CR LF after them: no sign, no leading zero unless the number is 0.</summary>
    private static ScanStatus ReadNumber(ReadOnlySpan<byte> data, ref int position, out int number)
    {
        number = 0;
        int start = position;
        while (position < data.Length && data[position] >= (byte)'0' && data[position] <= (byte)'9')
        {
            number = (number * 10) + (data[position] - (byte)'0');
            position++;
            if (position - start > MaxDigits)
            {
                return ScanStatus.Invalid;
            }
        }

        return CheckNumberEnd(data, start, position, out position);
    }

    private static ScanStatus CheckNumberEnd(ReadOnlySpan<byte> data, int start, int digitsEnd, out int position)
    {
        position = digitsEnd;
        int digits = digitsEnd - start;
        if (digitsEnd >= data.Length)
        {
            return digits > 1 && data[start] == (byte)'0' ? ScanStatus.Invalid : ScanStatus.Incomplete;
        }

        if (digits == 0 || (digits > 1 && data[start] == (byte)'0') || data[digitsEnd] != (byte)'\r')
        {
            return ScanStatus.Invalid;
        }

        if (digitsEnd + 1 >= data.Length)
        {
            return ScanStatus.Incomplete;
        }

        if (data[digitsEnd + 1] != (byte)'\n')
        {
            return ScanStatus.Invalid;
        }

        position = digitsEnd + 2;
        return ScanStatus.Complete;
    }
}
