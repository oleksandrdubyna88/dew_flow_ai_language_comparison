using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace App;

/// <summary>
/// All state of the service (R1) behind one lock (R26): every public method is one whole request.
/// </summary>
internal sealed class Ledger
{
    private sealed class Account(string id, long balance)
    {
        public string Id { get; } = id;
        public long Balance { get; set; } = balance;
    }

    private sealed record Transfer(string Id, string From, string To, long Amount, long Fee);

    // What a key remembers (R9): the request's body bytes and the reply given.
    private sealed record KeyRecord(byte[] Body, Reply Reply);

    private readonly object _gate = new();
    private readonly Dictionary<string, Account> _accounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Transfer> _transfers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, KeyRecord> _keys = new(StringComparer.Ordinal);
    private long _collected;

    public Reply CreateAccount(byte[] body)
    {
        using JsonDocument? doc = RequestJson.TryParse(body);
        string? text = RequestJson.StringMember(doc, "openingBalance");
        if (!Money.TryParse(text, out long opening))
        {
            return Replies.InvalidAmount;
        }
        lock (_gate)
        {
            string id = NewId(_accounts);
            _accounts[id] = new Account(id, opening);
            return Replies.AccountCreated(id, opening);
        }
    }

    public Reply GetAccount(string id)
    {
        lock (_gate)
        {
            return _accounts.TryGetValue(id, out Account? account)
                ? Replies.Account(account.Id, account.Balance)
                : Replies.NotFound;
        }
    }

    public Reply GetTransfer(string id)
    {
        lock (_gate)
        {
            return _transfers.TryGetValue(id, out Transfer? t)
                ? Replies.Transfer(200, t.Id, t.From, t.To, t.Amount, t.Fee)
                : Replies.NotFound;
        }
    }

    public Reply GetFees()
    {
        lock (_gate)
        {
            return Replies.Fees(_collected);
        }
    }

    /// <summary>R9, R10, R19, R22. The key is already known to be well formed.</summary>
    public Reply CreateTransfer(string key, byte[] body)
    {
        lock (_gate)
        {
            if (_keys.TryGetValue(key, out KeyRecord? record))
            {
                return body.AsSpan().SequenceEqual(record.Body) ? record.Reply : Replies.KeyMismatch;
            }
            Reply reply = DecideTransfer(body);
            _keys[key] = new KeyRecord(body, reply);
            return reply;
        }
    }

    // Caller holds the lock. Checks in the order of R19, then applies.
    private Reply DecideTransfer(byte[] body)
    {
        using JsonDocument? doc = RequestJson.TryParse(body);
        if (!Money.TryParse(RequestJson.StringMember(doc, "amount"), out long amount) || amount == 0)
        {
            return Replies.InvalidAmount;
        }
        JsonElement? from = RequestJson.Member(doc, "from");
        JsonElement? to = RequestJson.Member(doc, "to");
        if (RequestJson.SameValue(from, to))
        {
            return Replies.SameAccount;
        }
        if (!TryFindAccount(from, out Account? payer) || !TryFindAccount(to, out Account? payee))
        {
            return Replies.UnknownAccount;
        }
        long fee = Money.FeeOf(amount);
        if (payer.Balance < amount + fee)
        {
            return Replies.InsufficientFunds;
        }
        return Apply(payer, payee, amount, fee);
    }

    // Caller holds the lock; all three changes of R5 happen together.
    private Reply Apply(Account payer, Account payee, long amount, long fee)
    {
        payer.Balance -= amount + fee;
        payee.Balance += amount;
        _collected += fee;
        var transfer = new Transfer(NewId(_transfers), payer.Id, payee.Id, amount, fee);
        _transfers[transfer.Id] = transfer;
        return Replies.Transfer(201, transfer.Id, transfer.From, transfer.To, amount, fee);
    }

    private bool TryFindAccount(JsonElement? id, [NotNullWhen(true)] out Account? account)
    {
        account = null;
        if (RequestJson.TextOf(id) is { } text && _accounts.TryGetValue(text, out Account? found))
        {
            account = found;
            return true;
        }
        return false;
    }

    // A fresh lower-case UUID (R4, R5) that no earlier object of the same kind has.
    private static string NewId<T>(Dictionary<string, T> taken)
    {
        while (true)
        {
            string id = Guid.NewGuid().ToString("D", CultureInfo.InvariantCulture);
            if (!taken.ContainsKey(id))
            {
                return id;
            }
        }
    }
}
