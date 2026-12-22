using System.Text.Json;

namespace App;

// The reply of the engine: a status and a body.
readonly record struct Reply(int Status, byte[] Body);

// The registry, the answered rules and the one lock. Every request runs whole under `gate` (R29);
// nothing in here awaits, so the lock is never held across I/O.
sealed class Engine
{
    readonly object gate = new();
    readonly Registry registry = new();
    readonly Dictionary<string, byte[]> answered = new(StringComparer.Ordinal);

    // ---- POST /rules ----

    public Reply Evaluate(JsonElement[] steps)
    {
        lock (gate)
        {
            var results = new List<object?>(steps.Length);
            for (int i = 0; i < steps.Length; i++)
            {
                try
                {
                    results.Add(ApplyStep(steps[i]));
                }
                catch (RuleFailure f)
                {
                    return new Reply(f.Status, JsonOut.Error(f.Code, i));
                }
                catch (OverflowException)
                {
                    // a decimal that leaves its range cannot be an answer: the operation fails
                    return new Reply(422, JsonOut.Error("operation", i));
                }
            }
            return Answer(results);
        }
    }

    // R19: a fresh token, the body kept under it for GET /rules/<token>
    Reply Answer(List<object?> results)
    {
        string token = NewToken();
        byte[] body = JsonOut.Build(w =>
        {
            w.WriteStartObject();
            w.WriteString("rule", token);
            w.WritePropertyName("results");
            w.WriteStartArray();
            foreach (var r in results)
            {
                w.WriteStartObject();
                w.WritePropertyName("value");
                JsonOut.WriteValue(w, r);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        });
        answered.Add(token, body);
        return new Reply(200, body);
    }

    string NewToken()
    {
        while (true)
        {
            string token = Guid.NewGuid().ToString("N");
            if (!answered.ContainsKey(token)) return token;
        }
    }

    // ---- GET ----

    public Reply ReadObject(string name)
    {
        lock (gate)
        {
            var obj = registry.Find(name);
            if (obj is null) return new Reply(404, JsonOut.Error("unknown-object", null));
            return new Reply(200, JsonOut.Build(w => WriteObject(w, obj)));
        }
    }

    static void WriteObject(Utf8JsonWriter w, RegistryObject obj)
    {
        w.WriteStartObject();
        w.WriteString("name", obj.Name);
        w.WriteString("type", obj.TypeName);
        w.WritePropertyName("properties");
        w.WriteStartObject();
        foreach (var m in obj.Ordered)
        {
            if (m is not PropertyMember p) continue;
            w.WritePropertyName(p.Name);
            JsonOut.WriteValue(w, p.Get());
        }
        w.WriteEndObject();
        w.WriteEndObject();
    }

    public Reply ReadRule(string token)
    {
        lock (gate)
        {
            return answered.TryGetValue(token, out var body)
                ? new Reply(200, body)
                : new Reply(404, JsonOut.Error("unknown-rule", null));
        }
    }

    // ---- one step ----

    // The checks of R21 run in the order of its table; the first that holds decides (R22).
    object? ApplyStep(JsonElement step)
    {
        var shape = StepShape.Read(step);
        var obj = registry.Find(shape.ObjectName) ?? throw RuleFailure.UnknownObject();
        if (!obj.Members.TryGetValue(shape.MemberName, out var member)) throw RuleFailure.UnknownMember();
        return shape.Action switch
        {
            StepAction.Get => ReadProperty(member),
            StepAction.Set => SetProperty(member, step),
            _ => CallOperation(member, step),
        };
    }

    static object? ReadProperty(Member member)
    {
        if (member is not PropertyMember p) throw RuleFailure.NotAProperty();
        return p.Get();
    }

    static object? SetProperty(Member member, JsonElement step)
    {
        if (member is not PropertyMember p) throw RuleFailure.NotAProperty();
        if (p.Set is null) throw RuleFailure.ReadOnly();
        if (!step.TryGetProperty("value", out var value)) throw RuleFailure.Argument();
        p.Set(JsonConvert.ToType(value, p.Type));
        return p.Get();
    }

    static object? CallOperation(Member member, JsonElement step)
    {
        if (member is not OperationMember op) throw RuleFailure.NotCallable();
        var args = ReadArguments(step, op.Params.Length);
        var converted = new object?[args.Length];
        for (int i = 0; i < args.Length; i++)
            converted[i] = JsonConvert.ToType(args[i], op.Params[i].Type);
        return op.Run(converted);
    }

    // an absent `args` is an empty list (R17); an `args` that is no array is an argument failure (R21)
    static JsonElement[] ReadArguments(JsonElement step, int expected)
    {
        if (!step.TryGetProperty("args", out var args))
        {
            if (expected != 0) throw RuleFailure.Arity();
            return Array.Empty<JsonElement>();
        }
        if (args.ValueKind != JsonValueKind.Array) throw RuleFailure.Argument();
        if (args.GetArrayLength() != expected) throw RuleFailure.Arity();
        return args.EnumerateArray().ToArray();
    }
}

enum StepAction { Get, Set, Call }

// The three shapes of R17. A step of no shape is outside R17 (R30, never tested); it is answered as an argument failure.
readonly record struct StepShape(string ObjectName, StepAction Action, string MemberName)
{
    public static StepShape Read(JsonElement step)
    {
        if (step.ValueKind != JsonValueKind.Object) throw RuleFailure.Argument();
        string obj = RequiredString(step, "object");
        if (step.TryGetProperty("get", out var g)) return new(obj, StepAction.Get, AsString(g));
        if (step.TryGetProperty("set", out var s)) return new(obj, StepAction.Set, AsString(s));
        if (step.TryGetProperty("call", out var c)) return new(obj, StepAction.Call, AsString(c));
        throw RuleFailure.Argument();
    }

    static string RequiredString(JsonElement step, string name)
        => step.TryGetProperty(name, out var v) ? AsString(v) : throw RuleFailure.Argument();

    static string AsString(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.String) throw RuleFailure.Argument();
        try
        {
            return v.GetString() ?? throw RuleFailure.Argument();
        }
        catch (InvalidOperationException)
        {
            throw RuleFailure.Argument();
        }
    }
}
