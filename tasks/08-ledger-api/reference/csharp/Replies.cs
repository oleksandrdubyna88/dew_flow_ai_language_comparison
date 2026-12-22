using System.Text;

namespace App;

/// <summary>A finished reply: a status and the exact body bytes (what an idempotency key records, R9).</summary>
internal readonly record struct Reply(int Status, byte[] Body);

/// <summary>Builds the JSON bodies of R4, R5, R17, R18 and R25 by hand. Ids, money and codes are plain ASCII, so no escaping is needed.</summary>
internal static class Replies
{
    public static Reply Account(string id, long balance) =>
        Json(200, $"{{\"account\":{{\"id\":\"{id}\",\"balance\":\"{Money.Format(balance)}\"}}}}");

    public static Reply AccountCreated(string id, long balance) =>
        Json(201, $"{{\"account\":{{\"id\":\"{id}\",\"balance\":\"{Money.Format(balance)}\"}}}}");

    public static Reply Transfer(int status, string id, string from, string to, long amount, long fee) =>
        Json(status,
            $"{{\"transfer\":{{\"id\":\"{id}\",\"from\":\"{from}\",\"to\":\"{to}\","
            + $"\"amount\":\"{Money.Format(amount)}\",\"fee\":\"{Money.Format(fee)}\"}}}}");

    public static Reply Fees(long collected) =>
        Json(200, $"{{\"fees\":{{\"collected\":\"{Money.Format(collected)}\"}}}}");

    public static readonly Reply PayloadTooLarge = Error(413, "payload-too-large");
    public static readonly Reply KeyMissing = Error(400, "idempotency-key-missing");
    public static readonly Reply KeyMismatch = Error(409, "idempotency-key-mismatch");
    public static readonly Reply NotFound = Error(404, "not-found");
    public static readonly Reply InvalidAmount = Error(422, "invalid-amount");
    public static readonly Reply SameAccount = Error(422, "same-account");
    public static readonly Reply UnknownAccount = Error(422, "unknown-account");
    public static readonly Reply InsufficientFunds = Error(422, "insufficient-funds");
    public static readonly Reply Internal = Error(500, "internal-error");

    private static Reply Error(int status, string code) => Json(status, $"{{\"error\":\"{code}\"}}");

    private static Reply Json(int status, string text) => new(status, Encoding.UTF8.GetBytes(text));
}
