namespace App;

// All state changes happen under the one lock of Engine; these classes hold no lock of their own.

sealed class RegistryRoot : RegistryObject
{
    readonly Registry registry;

    public RegistryRoot(Registry registry) : base("registry", "registry", 1)
    {
        this.registry = registry;
        AddProperty("size", TypeSpec.Int, () => (long)registry.All.Count, null);
        AddOperation("find", new[] { new Param("id", TypeSpec.Int) }, Find);
        AddOperation("names", Array.Empty<Param>(), _ => registry.All.Select(o => o.Name).ToArray());
    }

    object? Find(object?[] args)
    {
        long id = (long)args[0]!;
        foreach (var o in registry.All)
            if (o.Id == id) return o.Name;
        throw RuleFailure.Operation();
    }
}

sealed class Gauge : RegistryObject
{
    string? label;
    readonly string unit;
    decimal reading;
    decimal offset;
    bool enabled;

    public Gauge(string name, long id, string? label, string unit, decimal reading, decimal offset, bool enabled)
        : base(name, "gauge", id)
    {
        this.label = label;
        this.unit = unit;
        this.reading = reading;
        this.offset = offset;
        this.enabled = enabled;

        AddProperty("label", TypeSpec.StrOrNull, () => this.label, v => this.label = (string?)v);
        AddProperty("unit", TypeSpec.Str, () => this.unit, null);
        AddProperty("reading", TypeSpec.Dec, () => this.reading, v => this.reading = (decimal)v!);
        AddProperty("offset", TypeSpec.Dec, () => this.offset, v => this.offset = (decimal)v!);
        AddProperty("enabled", TypeSpec.Bool, () => this.enabled, v => this.enabled = (bool)v!);
        AddOperation("corrected", Array.Empty<Param>(), _ => Corrected());
        AddOperation("rounded", new[] { new Param("digits", TypeSpec.Int) }, Rounded);
        AddOperation("shift", new[] { new Param("delta", TypeSpec.Dec) }, Shift);
        AddOperation("reset", Array.Empty<Param>(), _ => Reset());
    }

    decimal Corrected() => checked(reading + offset);

    object? Rounded(object?[] args)
    {
        long digits = (long)args[0]!;
        if (digits < 0 || digits > 4) throw RuleFailure.Operation();
        // R8: nearest, ties away from zero (decimal arithmetic, exact)
        return Math.Round(Corrected(), (int)digits, MidpointRounding.AwayFromZero);
    }

    object? Shift(object?[] args)
    {
        if (!enabled) throw RuleFailure.Operation();
        decimal next = checked(reading + (decimal)args[0]!);
        reading = next;
        return reading;
    }

    object? Reset()
    {
        reading = 0m;
        offset = 0m;
        return null;
    }
}

sealed class Counter : RegistryObject
{
    string? label;
    long count;
    long stride;
    long? limit;

    public Counter(string name, long id, string? label, long count, long stride, long? limit)
        : base(name, "counter", id)
    {
        this.label = label;
        this.count = count;
        this.stride = stride;
        this.limit = limit;

        AddProperty("label", TypeSpec.StrOrNull, () => this.label, v => this.label = (string?)v);
        AddProperty("count", TypeSpec.Int, () => this.count, null);
        AddProperty("stride", TypeSpec.Int, () => this.stride, v => this.stride = (long)v!);
        AddProperty("limit", TypeSpec.IntOrNull, () => this.limit, v => this.limit = (long?)v);
        AddOperation("increment", Array.Empty<Param>(), _ => Increment());
        AddOperation("cap", new[] { new Param("limit", TypeSpec.IntOrNull) }, Cap);
        AddOperation("reset", Array.Empty<Param>(), _ => Reset());
    }

    object? Increment()
    {
        // Int128 so that count + stride cannot wrap before the comparison with limit
        Int128 next = (Int128)count + stride;
        if (next > long.MaxValue || next < long.MinValue) throw RuleFailure.Operation();
        if (limit is long max && next > max) throw RuleFailure.Operation();
        count = (long)next;
        return count;
    }

    object? Cap(object?[] args)
    {
        limit = (long?)args[0];
        return limit;
    }

    object? Reset()
    {
        count = 0;
        return null;
    }
}

// R6: exactly these five objects, in this order (the order of `names`).
sealed class Registry
{
    public List<RegistryObject> All { get; } = new();
    readonly Dictionary<string, RegistryObject> byName = new(StringComparer.Ordinal);

    public Registry()
    {
        Add(new RegistryRoot(this));
        Add(new Gauge("boiler", 9007199254740993, "boiler room", "C", 21.5m, -0.25m, true));
        Add(new Gauge("attic", 72057594037927937, null, "C", -3.75m, 0.5m, false));
        Add(new Counter("visits", 1000000007, "front door", 0, 1, null));
        Add(new Counter("tickets", 9223372036854775807, "day pass", 10, 5, 25));
    }

    void Add(RegistryObject o)
    {
        All.Add(o);
        byName.Add(o.Name, o);
    }

    public RegistryObject? Find(string name) => byName.GetValueOrDefault(name);
}
