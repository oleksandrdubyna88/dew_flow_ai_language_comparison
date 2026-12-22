using System.Security.Cryptography;
using System.Text;

namespace App;

/// <summary>Passwords are kept as a salted SHA-256 digest (R28 leaves storage open).</summary>
static class Passwords
{
    public static byte[] NewSalt() => RandomNumberGenerator.GetBytes(16);

    public static byte[] Hash(byte[] salt, string password)
    {
        var text = Encoding.UTF8.GetBytes(password);
        var input = new byte[salt.Length + text.Length];
        salt.CopyTo(input, 0);
        text.CopyTo(input, salt.Length);
        return SHA256.HashData(input);
    }

    public static bool Matches(User user, string password) =>
        CryptographicOperations.FixedTimeEquals(user.PasswordHash, Hash(user.Salt, password));
}

/// <summary>R25, R26, R27.</summary>
static class UserHandlers
{
    public static Reply Register(Call c)
    {
        var inner = Members.Inner(c.Request.Body, "user");
        var username = Members.Get(inner, "username").AsString();
        if (!Rules.Username(username))
        {
            return Reply.Invalid("username");
        }
        var email = Members.Get(inner, "email").AsString();
        if (!Rules.Email(email))
        {
            return Reply.Invalid("email");
        }
        var password = Members.Get(inner, "password").AsString();
        if (!Rules.Password(password))
        {
            return Reply.Invalid("password");
        }
        if (c.Store.UsersByName.ContainsKey(username))
        {
            return Reply.Taken("username");
        }
        if (c.Store.UsersByEmail.ContainsKey(email))
        {
            return Reply.Taken("email");
        }
        var user = AddUser(c.Store, username, email, password);
        var token = Jwt.Issue(user.Username, c.NowSeconds);
        return Reply.Created(w => Render.UserObject(w, user, token));
    }

    static User AddUser(Store store, string username, string email, string password)
    {
        var salt = Passwords.NewSalt();
        var user = new User(username, email, salt, Passwords.Hash(salt, password));
        store.UsersByName[username] = user;
        store.UsersByEmail[email] = user;
        return user;
    }

    public static Reply Login(Call c)
    {
        var inner = Members.Inner(c.Request.Body, "user");
        var email = Members.Get(inner, "email").AsString();
        if (email is null)
        {
            return Reply.Invalid("email");
        }
        var password = Members.Get(inner, "password").AsString();
        if (password is null)
        {
            return Reply.Invalid("password");
        }
        var user = c.Store.UsersByEmail.GetValueOrDefault(email);
        if (user is null || !Passwords.Matches(user, password))
        {
            return Reply.Error(422, "email or password is invalid");
        }
        var token = Jwt.Issue(user.Username, c.NowSeconds);
        return Reply.Ok(w => Render.UserObject(w, user, token));
    }

    public static Reply Current(Call c)
    {
        var user = c.Me;
        var token = c.Token ?? "";
        return Reply.Ok(w => Render.UserObject(w, user, token));
    }
}
