namespace App;

/// <summary>
/// The carry-over of one connection (R8): bytes received and not yet consumed. Lines are cut at line feeds, so a
/// request may arrive in any number of pieces and a piece may hold several requests.
/// </summary>
sealed class LineBuffer
{
    public const int MaxLine = 1_048_576;

    const int InitialSize = 8192;
    const int MinRead = 4096;
    const int MaxKept = 64 * 1024;

    byte[] buffer = new byte[InitialSize];
    int start;
    int end;
    int scanned;

    public bool IsEmpty => start == end;

    /// <summary>True when more than the longest allowed line is held and no line feed is among it.</summary>
    public bool IsOverlong => end - start > MaxLine;

    /// <summary>Room for the next read. Compacts or grows the buffer so that there is always some.</summary>
    public Memory<byte> FreeSpace()
    {
        if (start == end)
        {
            Reset();
        }
        if (buffer.Length - end < MinRead)
        {
            MakeRoom();
        }
        return buffer.AsMemory(end);
    }

    public void Commit(int count) => end += count;

    /// <summary>The next complete line without its line feed, or false when the line feed has not arrived yet.</summary>
    public bool TryTakeLine(out ReadOnlySpan<byte> line)
    {
        int lf = buffer.AsSpan(scanned, end - scanned).IndexOf((byte)'\n');
        if (lf < 0)
        {
            scanned = end;
            line = default;
            return false;
        }
        int lineEnd = scanned + lf;
        line = buffer.AsSpan(start, lineEnd - start);
        start = lineEnd + 1;
        scanned = start;
        return true;
    }

    void Reset()
    {
        start = end = scanned = 0;
        if (buffer.Length > MaxKept)
        {
            buffer = new byte[InitialSize];
        }
    }

    void MakeRoom()
    {
        int held = end - start;
        if (start > 0 && buffer.Length - held >= MinRead * 2)
        {
            Buffer.BlockCopy(buffer, start, buffer, 0, held);
        }
        else
        {
            var bigger = new byte[Math.Max(buffer.Length * 2, held + MinRead * 2)];
            Buffer.BlockCopy(buffer, start, bigger, 0, held);
            buffer = bigger;
        }
        scanned -= start;
        start = 0;
        end = held;
    }
}
