namespace App;

// The state and the rules of sections 3.2 and 3.3. Not thread-safe: the host serializes all calls.
//
// Memory: one KeyState per live key and one Window (four aggregates) per existing window, so the
// state follows the live keys (R22, R23). Closed windows and expired keys are dropped at once.
internal sealed class StreamProcessor
{
    private const long WindowSize = 10_000; // W
    private const long Slide = 5_000;       // S
    private const long Lateness = 3_000;    // L

    private readonly OutputBuffer _out;
    private readonly Dictionary<string, KeyState> _keys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, KeyState>.AlternateLookup<ReadOnlySpan<char>> _lookup;
    // Every existing window, the one that closes first on top (start, then key).
    private readonly PriorityQueue<Window, Window> _open = new(WindowOrder.Instance);
    private readonly List<string> _expiring = new();

    private bool _hasMax;
    private long _maxTs;
    private long _accepted;
    private long _late;

    public StreamProcessor(OutputBuffer output)
    {
        _out = output;
        _lookup = _keys.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    public void WriteReady()
    {
        _out.Append("{\"type\":\"ready\"}");
        _out.EndLine();
    }

    public void Handle(ParsedEvent e)
    {
        if (IsLate(e.Ts))
        {
            WriteLate(e);
            _late++;
            return;
        }
        Accept(e);
        _accepted++;
        if (_hasMax && e.Ts <= _maxTs) return;
        _hasMax = true;
        _maxTs = e.Ts;
        Advance(_maxTs - Lateness);
    }

    // R15: as if the watermark passed every window end, then the end line.
    public void Flush()
    {
        Advance(long.MaxValue);
        _out.Append("{\"type\":\"end\",\"accepted\":");
        _out.Append(_accepted);
        _out.Append(",\"late\":");
        _out.Append(_late);
        _out.Append('}');
        _out.EndLine();
    }

    private bool IsLate(long ts) => _hasMax && ts < _maxTs - Lateness;

    private void Accept(ParsedEvent e)
    {
        var state = FindOrAddKey(e.Key);
        var top = FloorToSlide(e.Ts);
        AddToWindow(state, top - Slide, e.Value);
        AddToWindow(state, top, e.Value);
    }

    private KeyState FindOrAddKey(ReadOnlySpan<char> key)
    {
        if (_lookup.TryGetValue(key, out var existing)) return existing;
        var name = new string(key);
        var created = new KeyState(name);
        _keys.Add(name, created);
        return created;
    }

    private void AddToWindow(KeyState state, long start, long value)
    {
        var window = state.Find(start);
        if (window is not null)
        {
            window.Add(value);
            return;
        }
        window = state.Create(start, value);
        _open.Enqueue(window, window);
    }

    // The largest multiple of the slide not above t; right for negative t as well.
    private static long FloorToSlide(long t)
    {
        var quotient = t / Slide;
        if (t % Slide != 0 && t < 0) quotient--;
        return quotient * Slide;
    }

    // R12 and R13: close every window ending at or below the watermark, then expire emptied keys.
    private void Advance(long watermark)
    {
        while (_open.Count > 0 && EndsAtOrBelow(_open.Peek(), watermark))
        {
            CloseWindow(_open.Dequeue());
        }
        ExpireEmptied();
    }

    private static bool EndsAtOrBelow(Window window, long watermark) => window.Start + WindowSize <= watermark;

    private void CloseWindow(Window window)
    {
        WriteWindow(window);
        var owner = window.Owner;
        owner.Remove(window);
        if (owner.WindowCount != 0) return;
        _keys.Remove(owner.Key);
        _expiring.Add(owner.Key);
    }

    private void ExpireEmptied()
    {
        if (_expiring.Count == 0) return;
        _expiring.Sort(StringComparer.Ordinal);
        foreach (var key in _expiring)
        {
            _out.Append("{\"type\":\"expired\",\"key\":\"");
            _out.Append(key);
            _out.Append("\"}");
            _out.EndLine();
        }
        _expiring.Clear();
    }

    private void WriteWindow(Window w)
    {
        _out.Append("{\"type\":\"window\",\"key\":\"");
        _out.Append(w.Owner.Key);
        _out.Append("\",\"start\":");
        _out.Append(w.Start);
        _out.Append(",\"end\":");
        _out.Append(w.Start + WindowSize);
        _out.Append(",\"count\":");
        _out.Append(w.Count);
        _out.Append(",\"sum\":");
        _out.Append(w.Sum);
        _out.Append(",\"min\":");
        _out.Append(w.Min);
        _out.Append(",\"max\":");
        _out.Append(w.Max);
        _out.Append('}');
        _out.EndLine();
    }

    private void WriteLate(ParsedEvent e)
    {
        _out.Append("{\"type\":\"late\",\"key\":\"");
        _out.Append(e.Key);
        _out.Append("\",\"ts\":");
        _out.Append(e.Ts);
        _out.Append('}');
        _out.EndLine();
    }
}
