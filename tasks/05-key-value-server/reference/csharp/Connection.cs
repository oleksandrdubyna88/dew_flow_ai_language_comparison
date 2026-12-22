using System.Buffers;
using System.Net.Sockets;

namespace App;

/// <summary>
/// One client. The loop reads, cuts whole frames out of a carry-over buffer, runs each frame against the store,
/// and sends the replies in the order of the frames before it reads again. While a client does not read its
/// replies, the send waits and this connection reads nothing more; no other connection waits for it.
/// </summary>
internal sealed class Connection
{
    private const int InitialBuffer = 8 * 1024;
    private const int ShrinkAbove = 64 * 1024;
    private const int MinFreeSpace = 512;
    private const int LargeFrame = 256 * 1024;

    private readonly Socket _socket;
    private readonly Store _store;
    private readonly ReplyWriter _writer;
    private readonly List<(int Offset, int Length)> _elements = new();
    private byte[] _buffer = Allocate(InitialBuffer);
    private int _start;
    private int _end;
    private int _needed;

    private Connection(Socket socket, Store store)
    {
        _socket = socket;
        _store = store;
        _writer = new ReplyWriter(socket);
    }

    /// <summary>Serves one client until it ends. Never throws: an error ends this client only.</summary>
    public static async Task ServeAsync(Socket socket, Store store)
    {
        var connection = new Connection(socket, store);
        try
        {
            socket.NoDelay = true;
            await connection.RunAsync();
        }
        catch (Exception error) when (IsClientError(error))
        {
            // The client went away or reset the connection: drop it.
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"connection ended by {error.GetType().Name}: {error.Message}");
        }
        finally
        {
            connection.Close();
        }
    }

    private static bool IsClientError(Exception error) =>
        error is SocketException or IOException or ObjectDisposedException or OperationCanceledException;

    private async Task RunAsync()
    {
        while (true)
        {
            MakeRoom();
            int received = await _socket.ReceiveAsync(_buffer.AsMemory(_end), SocketFlags.None);
            if (received == 0)
            {
                return;
            }

            _end += received;
            if (!await ProcessFramesAsync())
            {
                return;
            }
        }
    }

    /// <summary>Runs every whole frame in the buffer, then sends the replies. False when the bytes are not frames.</summary>
    private async Task<bool> ProcessFramesAsync()
    {
        _needed = 0;
        while (_start < _end)
        {
            ReadOnlySpan<byte> pending = _buffer.AsSpan(_start, _end - _start);
            ScanStatus status = FrameScanner.Scan(pending, _elements, out int consumed, out int needed);
            if (status == ScanStatus.Incomplete)
            {
                _needed = needed;
                break;
            }

            if (status == ScanStatus.Invalid)
            {
                await _writer.AppendAsync(Reply.Protocol);
                await _writer.FlushAsync();
                return false;
            }

            byte[][] request = TakeElements(pending);
            _start += consumed;
            await _writer.AppendAsync(Commands.Execute(_store, request));
        }

        await _writer.FlushAsync();
        return true;
    }

    private byte[][] TakeElements(ReadOnlySpan<byte> frame)
    {
        var request = new byte[_elements.Count][];
        for (int i = 0; i < request.Length; i++)
        {
            (int offset, int length) = _elements[i];
            request[i] = length == 0 ? Array.Empty<byte>() : frame.Slice(offset, length).ToArray();
        }

        return request;
    }

    /// <summary>Makes sure there is space after the received bytes: it moves them to the front or grows the buffer.</summary>
    private void MakeRoom()
    {
        if (_start == _end)
        {
            _start = 0;
            _end = 0;
            _needed = 0;
            if (_buffer.Length > ShrinkAbove)
            {
                Resize(InitialBuffer);
            }

            return;
        }

        int pending = _end - _start;
        int want = _needed > 0 ? _needed : pending + MinFreeSpace;
        if (_buffer.Length - _start >= want && _buffer.Length > _end)
        {
            return;
        }

        int capacity = _buffer.Length >= want ? _buffer.Length : (_needed > 0 ? _needed : Math.Max(want, _buffer.Length * 2));
        Resize(capacity);
    }

    /// <summary>Moves the unprocessed bytes to the front of a buffer of the given size (a new one when it differs).</summary>
    private void Resize(int capacity)
    {
        int pending = _end - _start;
        byte[] old = _buffer;
        byte[] next = capacity == old.Length ? old : Allocate(capacity);
        Buffer.BlockCopy(old, _start, next, 0, pending);
        if (!ReferenceEquals(next, old))
        {
            Free(old);
        }

        _buffer = next;
        _start = 0;
        _end = pending;
    }

    /// <summary>
    /// The small standard buffer comes from the shared pool and a buffer for the largest frames from a bounded pool
    /// of our own; any other size is a plain array that the GC frees.
    /// </summary>
    private static byte[] Allocate(int capacity)
    {
        if (capacity <= InitialBuffer)
        {
            return ArrayPool<byte>.Shared.Rent(InitialBuffer);
        }

        return capacity > LargeFrame && capacity <= LargeBufferPool.BufferSize ? LargeBufferPool.Rent() : new byte[capacity];
    }

    private static void Free(byte[] buffer)
    {
        if (buffer.Length == InitialBuffer)
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        else if (buffer.Length == LargeBufferPool.BufferSize)
        {
            LargeBufferPool.Return(buffer);
        }
    }

    private void Close()
    {
        try
        {
            _socket.Shutdown(SocketShutdown.Send);
        }
        catch (Exception)
        {
            // The connection may be reset already.
        }

        _socket.Dispose();
        _writer.Release();
        Free(_buffer);
    }
}
