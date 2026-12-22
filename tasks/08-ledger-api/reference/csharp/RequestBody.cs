using System.Buffers;

namespace App;

/// <summary>
/// The body of one request. Kestrel's own size limit is left at its default; the 4 096-byte limit of R24 is
/// checked here. A body that is too long is read and thrown away (so the client can finish sending and read
/// the 413), but only up to <see cref="DrainLimit"/> bytes; past that the connection is closed after the reply.
/// </summary>
internal sealed record RequestBody(byte[] Bytes, bool TooLarge, bool CloseAfterReply)
{
    public const int MaxBytes = 4096;
    private const long DrainLimit = 1L << 20;
    private const int ChunkSize = 8192;

    public static async Task<RequestBody> ReadAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength is long declared && declared > DrainLimit)
        {
            return new RequestBody([], TooLarge: true, CloseAfterReply: true);
        }
        byte[] kept = new byte[MaxBytes + 1];
        int keptLength = 0;
        long total = 0;
        byte[] chunk = ArrayPool<byte>.Shared.Rent(ChunkSize);
        try
        {
            while (true)
            {
                int n = await request.Body.ReadAsync(chunk.AsMemory(0, ChunkSize), ct);
                if (n == 0)
                {
                    break;
                }
                total += n;
                keptLength += CopyKept(chunk, n, kept, keptLength);
                if (total > DrainLimit)
                {
                    return new RequestBody([], TooLarge: true, CloseAfterReply: true);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
        return total > MaxBytes
            ? new RequestBody([], TooLarge: true, CloseAfterReply: false)
            : new RequestBody(kept.AsSpan(0, keptLength).ToArray(), TooLarge: false, CloseAfterReply: false);
    }

    private static int CopyKept(byte[] chunk, int count, byte[] kept, int keptLength)
    {
        int room = kept.Length - keptLength;
        int take = Math.Min(room, count);
        if (take > 0)
        {
            Buffer.BlockCopy(chunk, 0, kept, keptLength, take);
        }
        return Math.Max(take, 0);
    }
}
