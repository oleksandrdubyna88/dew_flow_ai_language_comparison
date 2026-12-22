using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace App;

internal enum IncrStatus
{
    Done,
    NotInteger,
    Overflow,
}

/// <summary>
/// The one store for all connections. Every public method is one whole command under one lock.
/// Time is a monotonic millisecond clock. An entry with no expiry holds long.MaxValue as its expiry instant.
/// </summary>
internal sealed class Store
{
    public const long NoLifetime = -1;

    private const long NoExpiry = long.MaxValue;
    private const int MinTrimCapacity = 1024;

    private static readonly long Origin = Stopwatch.GetTimestamp();

    private readonly object _gate = new();
    private readonly Dictionary<byte[], Entry> _map = new(ByteArrayComparer.Instance);
    private long _earliestExpiry = NoExpiry;

    public static long Now => Stopwatch.GetElapsedTime(Origin).Ticks / TimeSpan.TicksPerMillisecond;

    /// <summary>Stores the value. A lifetime of NoLifetime leaves the entry without expiry.</summary>
    public void Set(byte[] key, byte[] value, long lifetimeMs)
    {
        lock (_gate)
        {
            long expiry = ExpiryAfter(Now, lifetimeMs);
            ref Entry slot = ref CollectionsMarshal.GetValueRefOrAddDefault(_map, key, out _);
            slot = new Entry(value, expiry);
            NoteExpiry(expiry);
        }
    }

    /// <summary>The current value, or null when the entry does not exist.</summary>
    public byte[]? Get(byte[] key)
    {
        lock (_gate)
        {
            ref Entry entry = ref Find(key, Now);
            return Unsafe.IsNullRef(ref entry) ? null : entry.Value;
        }
    }

    /// <summary>Removes the entries of the keys, in order, and counts those that existed.</summary>
    public long Delete(byte[][] keys, int firstKey)
    {
        lock (_gate)
        {
            long now = Now;
            long removed = 0;
            for (int i = firstKey; i < keys.Length; i++)
            {
                if (RemoveLive(keys[i], now))
                {
                    removed++;
                }
            }

            return removed;
        }
    }

    /// <summary>Gives an existing entry a new expiry instant. False when the entry does not exist.</summary>
    public bool Expire(byte[] key, long lifetimeMs)
    {
        lock (_gate)
        {
            long now = Now;
            ref Entry entry = ref Find(key, now);
            if (Unsafe.IsNullRef(ref entry))
            {
                return false;
            }

            entry.ExpiresAt = ExpiryAfter(now, lifetimeMs);
            NoteExpiry(entry.ExpiresAt);
            return true;
        }
    }

    /// <summary>Adds 1 to the integer text of the entry. A missing entry starts from 0 and has no expiry.</summary>
    public IncrStatus Increment(byte[] key, out long result)
    {
        lock (_gate)
        {
            ref Entry entry = ref Find(key, Now);
            if (Unsafe.IsNullRef(ref entry))
            {
                _map[key] = new Entry(IntegerText.Format(1), NoExpiry);
                result = 1;
                return IncrStatus.Done;
            }

            return IncrementEntry(ref entry, out result);
        }
    }

    /// <summary>Removes every expired entry and gives back memory that the table does not need any more.</summary>
    public void Sweep()
    {
        lock (_gate)
        {
            long now = Now;
            if (now >= _earliestExpiry)
            {
                RemoveExpired(now);
            }

            TrimTable();
        }
    }

    private static IncrStatus IncrementEntry(ref Entry entry, out long result)
    {
        result = 0;
        if (!IntegerText.TryParse(entry.Value, out long current))
        {
            return IncrStatus.NotInteger;
        }

        if (current == long.MaxValue)
        {
            return IncrStatus.Overflow;
        }

        result = current + 1;
        entry.Value = IntegerText.Format(result);
        return IncrStatus.Done;
    }

    private static long ExpiryAfter(long now, long lifetimeMs) =>
        lifetimeMs == NoLifetime ? NoExpiry : now + lifetimeMs;

    private void NoteExpiry(long expiry)
    {
        if (expiry < _earliestExpiry)
        {
            _earliestExpiry = expiry;
        }
    }

    private ref Entry Find(byte[] key, long now)
    {
        ref Entry entry = ref CollectionsMarshal.GetValueRefOrNullRef(_map, key);
        if (Unsafe.IsNullRef(ref entry) || now < entry.ExpiresAt)
        {
            return ref entry;
        }

        _map.Remove(key);
        return ref Unsafe.NullRef<Entry>();
    }

    private bool RemoveLive(byte[] key, long now)
    {
        ref Entry entry = ref Find(key, now);
        return !Unsafe.IsNullRef(ref entry) && _map.Remove(key);
    }

    private void RemoveExpired(long now)
    {
        long next = NoExpiry;
        foreach (KeyValuePair<byte[], Entry> pair in _map)
        {
            long expiry = pair.Value.ExpiresAt;
            if (expiry <= now)
            {
                _map.Remove(pair.Key);
            }
            else if (expiry < next)
            {
                next = expiry;
            }
        }

        _earliestExpiry = next;
    }

    private void TrimTable()
    {
        int capacity = _map.EnsureCapacity(0);
        if (capacity > MinTrimCapacity && _map.Count < capacity / 4)
        {
            _map.TrimExcess();
        }
    }

    private struct Entry
    {
        public byte[] Value;
        public long ExpiresAt;

        public Entry(byte[] value, long expiresAt)
        {
            Value = value;
            ExpiresAt = expiresAt;
        }
    }
}
