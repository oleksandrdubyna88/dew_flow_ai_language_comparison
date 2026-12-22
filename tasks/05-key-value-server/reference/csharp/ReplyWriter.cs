using System.Buffers;
using System.Buffers.Text;
using System.Net.Sockets;

namespace App;

/// <summary>
/// Collects the replies of one connection in a small buffer and sends them. Every send is awaited, so a client
/// that does not read stops only its own connection loop. A large payload is sent from its own array, not copied.
/// </summary>
internal sealed class ReplyWriter
{
    private const int BufferSize = 16 * 1024;
    private const int CopyLimit = 4 * 1024;
    private const int MaxHeader = 16;

    private static readonly byte[] CrLf = "\r\n"u8.ToArray();

    private readonly Socket _socket;
    private byte[]? _buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
    private int _count;

    public ReplyWriter(Socket socket)
    {
        _socket = socket;
    }

    public async ValueTask AppendAsync(Reply reply)
    {
        switch (reply.Kind)
        {
            case ReplyKind.Raw:
                await PutAsync(reply.Data!);
                break;
            case ReplyKind.Integer:
                await PutIntegerAsync(reply.Number);
                break;
            default:
                await PutBulkAsync(reply.Data!);
                break;
        }
    }

    public async ValueTask FlushAsync()
    {
        if (_count == 0)
        {
            return;
        }

        int size = _count;
        _count = 0;
        await SendAllAsync(_buffer!.AsMemory(0, size));
    }

    public void Release()
    {
        byte[]? buffer = _buffer;
        _buffer = null;
        _count = 0;
        if (buffer is not null)
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async ValueTask PutAsync(ReadOnlyMemory<byte> bytes)
    {
        await EnsureRoomAsync(bytes.Length);
        bytes.Span.CopyTo(_buffer.AsSpan(_count));
        _count += bytes.Length;
    }

    private async ValueTask PutIntegerAsync(long number)
    {
        await EnsureRoomAsync(MaxHeader + 8);
        _buffer![_count++] = (byte)':';
        _count += FormatNumber(number);
        PutCrLf();
    }

    private async ValueTask PutBulkAsync(byte[] payload)
    {
        await EnsureRoomAsync(MaxHeader + 8 + Math.Min(payload.Length, CopyLimit));
        _buffer![_count++] = (byte)'$';
        _count += FormatNumber(payload.Length);
        PutCrLf();
        if (payload.Length <= CopyLimit)
        {
            payload.CopyTo(_buffer.AsSpan(_count));
            _count += payload.Length;
            PutCrLf();
            return;
        }

        await FlushAsync();
        await SendAllAsync(payload);
        await PutAsync(CrLf);
    }

    private int FormatNumber(long number)
    {
        Utf8Formatter.TryFormat(number, _buffer.AsSpan(_count), out int written);
        return written;
    }

    private void PutCrLf()
    {
        _buffer![_count++] = (byte)'\r';
        _buffer[_count++] = (byte)'\n';
    }

    private async ValueTask EnsureRoomAsync(int size)
    {
        if (_buffer!.Length - _count < size)
        {
            await FlushAsync();
        }
    }

    private async ValueTask SendAllAsync(ReadOnlyMemory<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            int sent = await _socket.SendAsync(bytes, SocketFlags.None);
            bytes = bytes[sent..];
        }
    }
}
