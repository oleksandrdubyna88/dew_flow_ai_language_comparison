using System.Text;

namespace App;

internal enum ReplyKind
{
    Raw,
    Integer,
    Bulk,
}

/// <summary>
/// One reply. Raw holds the complete wire bytes of a status, error or null reply.
/// Integer holds a number. Bulk holds the payload bytes, which are never changed after they are stored.
/// </summary>
internal readonly struct Reply
{
    public static readonly Reply Pong = FromText("+PONG\r\n");
    public static readonly Reply Ok = FromText("+OK\r\n");
    public static readonly Reply Null = FromText("$-1\r\n");
    public static readonly Reply NotInteger = FromText("-ERR value is not an integer or out of range\r\n");
    public static readonly Reply Overflow = FromText("-ERR increment or decrement would overflow\r\n");
    public static readonly Reply WrongArguments = FromText("-ERR wrong number of arguments\r\n");
    public static readonly Reply UnknownCommand = FromText("-ERR unknown command\r\n");
    public static readonly Reply Syntax = FromText("-ERR syntax error\r\n");
    public static readonly Reply Protocol = FromText("-ERR protocol error\r\n");
    public static readonly Reply One = FromInteger(1);
    public static readonly Reply Zero = FromInteger(0);

    public Reply(ReplyKind kind, long number, byte[]? data)
    {
        Kind = kind;
        Number = number;
        Data = data;
    }

    public ReplyKind Kind { get; }

    public long Number { get; }

    public byte[]? Data { get; }

    public static Reply FromInteger(long number) => new(ReplyKind.Integer, number, null);

    public static Reply FromBulk(byte[] payload) => new(ReplyKind.Bulk, 0, payload);

    private static Reply FromText(string wire) => new(ReplyKind.Raw, 0, Encoding.ASCII.GetBytes(wire));
}
