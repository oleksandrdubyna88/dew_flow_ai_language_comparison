namespace App;

/// <summary>Turns one request (the command name and its arguments) into one reply, using the store.</summary>
internal static class Commands
{
    private const int MaxNameLength = 16;
    private const long MillisecondsPerSecond = 1000;

    public static Reply Execute(Store store, byte[][] request)
    {
        return AsciiUpper(request[0]) switch
        {
            "PING" => request.Length == 1 ? Reply.Pong : Reply.WrongArguments,
            "SET" => Set(store, request),
            "GET" => request.Length == 2 ? Get(store, request[1]) : Reply.WrongArguments,
            "DEL" => request.Length >= 2 ? Reply.FromInteger(store.Delete(request, 1)) : Reply.WrongArguments,
            "EXPIRE" => Expire(store, request, MillisecondsPerSecond),
            "PEXPIRE" => Expire(store, request, 1),
            "INCR" => request.Length == 2 ? Increment(store, request[1]) : Reply.WrongArguments,
            _ => Reply.UnknownCommand,
        };
    }

    private static Reply Get(Store store, byte[] key)
    {
        byte[]? value = store.Get(key);
        return value is null ? Reply.Null : Reply.FromBulk(value);
    }

    private static Reply Set(Store store, byte[][] request)
    {
        if (request.Length == 3)
        {
            store.Set(request[1], request[2], Store.NoLifetime);
            return Reply.Ok;
        }

        if (request.Length != 5)
        {
            return Reply.WrongArguments;
        }

        return SetWithLifetime(store, request);
    }

    private static Reply SetWithLifetime(Store store, byte[][] request)
    {
        long unitMs = request[3].Length == 2 ? UnitOf(request[3]) : 0;
        if (unitMs == 0)
        {
            return Reply.Syntax;
        }

        if (!IntegerText.TryParseLifetimeMs(request[4], unitMs, out long lifetimeMs))
        {
            return Reply.NotInteger;
        }

        store.Set(request[1], request[2], lifetimeMs);
        return Reply.Ok;
    }

    /// <summary>The unit of an option name in milliseconds: EX is seconds, PX is milliseconds, else 0.</summary>
    private static long UnitOf(byte[] option)
    {
        return AsciiUpper(option) switch
        {
            "EX" => MillisecondsPerSecond,
            "PX" => 1,
            _ => 0,
        };
    }

    private static Reply Expire(Store store, byte[][] request, long unitMs)
    {
        if (request.Length != 3)
        {
            return Reply.WrongArguments;
        }

        if (!IntegerText.TryParseLifetimeMs(request[2], unitMs, out long lifetimeMs))
        {
            return Reply.NotInteger;
        }

        return store.Expire(request[1], lifetimeMs) ? Reply.One : Reply.Zero;
    }

    private static Reply Increment(Store store, byte[] key)
    {
        return store.Increment(key, out long result) switch
        {
            IncrStatus.Done => Reply.FromInteger(result),
            IncrStatus.Overflow => Reply.Overflow,
            _ => Reply.NotInteger,
        };
    }

    /// <summary>The name in upper case, with ASCII letters only changed. A name that is too long is never a command.</summary>
    private static string AsciiUpper(byte[] name)
    {
        if (name.Length > MaxNameLength)
        {
            return string.Empty;
        }

        return string.Create(name.Length, name, static (chars, bytes) =>
        {
            for (int i = 0; i < chars.Length; i++)
            {
                byte b = bytes[i];
                chars[i] = b is >= (byte)'a' and <= (byte)'z' ? (char)(b - 32) : (char)b;
            }
        });
    }
}
