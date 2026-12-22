namespace App;

// One sliding window of one key: only the four running aggregates, never the events.
internal sealed class Window
{
    public Window(KeyState owner, long start, long firstValue)
    {
        Owner = owner;
        Start = start;
        Count = 1;
        Sum = firstValue;
        Min = firstValue;
        Max = firstValue;
    }

    public KeyState Owner { get; }
    public long Start { get; }
    public long Count { get; private set; }
    public long Sum { get; private set; }
    public long Min { get; private set; }
    public long Max { get; private set; }

    public void Add(long value)
    {
        Count++;
        Sum = unchecked(Sum + value);
        if (value < Min) Min = value;
        if (value > Max) Max = value;
    }
}

// The existing windows of one live key. A live key has at most three (R22) once an advance is done;
// while an accepted event is in, before its advance closes the old ones, there can be five
// (up to three old ones and the two new windows of the event).
internal sealed class KeyState
{
    private readonly Window?[] _slots = new Window?[5];

    public KeyState(string key)
    {
        Key = key;
    }

    public string Key { get; }
    public int WindowCount { get; private set; }

    public Window? Find(long start)
    {
        foreach (var slot in _slots)
        {
            if (slot is not null && slot.Start == start) return slot;
        }
        return null;
    }

    public Window Create(long start, long firstValue)
    {
        var window = new Window(this, start, firstValue);
        for (var i = 0; i < _slots.Length; i++)
        {
            if (_slots[i] is not null) continue;
            _slots[i] = window;
            WindowCount++;
            return window;
        }
        throw new InvalidOperationException("a key holds more than five windows");
    }

    public void Remove(Window window)
    {
        for (var i = 0; i < _slots.Length; i++)
        {
            if (!ReferenceEquals(_slots[i], window)) continue;
            _slots[i] = null;
            WindowCount--;
            return;
        }
    }
}

// Close order of R12: window start first, then the key as byte sequence (ASCII, so ordinal).
internal sealed class WindowOrder : IComparer<Window>
{
    public static readonly WindowOrder Instance = new();

    public int Compare(Window? x, Window? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        var byStart = x.Start.CompareTo(y.Start);
        return byStart != 0 ? byStart : string.CompareOrdinal(x.Owner.Key, y.Owner.Key);
    }
}
