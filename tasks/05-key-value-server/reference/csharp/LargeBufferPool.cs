namespace App;

/// <summary>
/// A small pool of receive buffers for the largest requests (a 1 MiB value and its frame). It keeps at most
/// MaxKept buffers, so it holds a bounded amount of memory; the rest are plain arrays that the GC frees.
/// </summary>
internal static class LargeBufferPool
{
    /// <summary>A 1 MiB value plus a 512-byte key plus the frame headers fit in this size.</summary>
    public const int BufferSize = (1024 * 1024) + 4096;

    private const int MaxKept = 4;

    private static readonly object Gate = new();
    private static readonly Stack<byte[]> Kept = new();

    public static byte[] Rent()
    {
        lock (Gate)
        {
            if (Kept.TryPop(out byte[]? buffer))
            {
                return buffer;
            }
        }

        return new byte[BufferSize];
    }

    public static void Return(byte[] buffer)
    {
        lock (Gate)
        {
            if (Kept.Count < MaxKept)
            {
                Kept.Push(buffer);
            }
        }
    }
}
