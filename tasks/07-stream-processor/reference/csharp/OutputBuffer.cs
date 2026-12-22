using System.Globalization;

namespace App;

// Collects output lines in a byte buffer and writes them to the sink in few large writes.
// A line is never split between two writes: the buffer is only flushed between lines.
internal sealed class OutputBuffer
{
    private const int Capacity = 1 << 16;
    private const int FlushAt = 48 * 1024; // the longest line is far below 16 KiB, so a line always fits

    private readonly Stream _sink;
    private readonly byte[] _buffer = new byte[Capacity];
    private int _length;

    public OutputBuffer(Stream sink)
    {
        _sink = sink;
    }

    public void Append(string ascii)
    {
        foreach (var c in ascii) _buffer[_length++] = (byte)c;
    }

    public void Append(ReadOnlySpan<char> ascii)
    {
        foreach (var c in ascii) _buffer[_length++] = (byte)c;
    }

    public void Append(char ascii)
    {
        _buffer[_length++] = (byte)ascii;
    }

    public void Append(long number)
    {
        number.TryFormat(_buffer.AsSpan(_length), out var written, default, CultureInfo.InvariantCulture);
        _length += written;
    }

    // Ends the current line; writes out when enough is buffered.
    public void EndLine()
    {
        _buffer[_length++] = (byte)'\n';
        if (_length >= FlushAt) Flush();
    }

    public void Flush()
    {
        if (_length == 0) return;
        _sink.Write(_buffer, 0, _length);
        _sink.Flush();
        _length = 0;
    }
}
