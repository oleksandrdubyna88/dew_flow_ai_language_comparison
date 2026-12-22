namespace App;

enum AuthMode
{
    /// <summary>The Authorization header is ignored.</summary>
    None,

    /// <summary>Anonymous without the header; a bad header is 401.</summary>
    Optional,

    /// <summary>A valid token is needed.</summary>
    Required,
}

/// <summary>A request that has passed authentication, with the clock reading of its turn.</summary>
sealed class Call(Request request, Store store, DateTime now, User? requester, string? token)
{
    public Request Request { get; } = request;

    public Store Store { get; } = store;

    public DateTime Now { get; } = now;

    /// <summary>The user the token names, or null when the request is anonymous (R8).</summary>
    public User? Requester { get; } = requester;

    /// <summary>The token the request carried, unchanged (R27).</summary>
    public string? Token { get; } = token;

    public string Segment(int index) => Request.Segments[index];

    public long NowSeconds => new DateTimeOffset(Now, TimeSpan.Zero).ToUnixTimeSeconds();

    public string NowText => Render.Time(Now);

    /// <summary>The requester of an endpoint whose row says required.</summary>
    public User Me => Requester ?? throw new InvalidOperationException("no requester on a required endpoint");
}

delegate Reply Handler(Call call);

sealed record Route(AuthMode Auth, Handler Handler);

/// <summary>R20 as code: finds the endpoint, applies R8 and R24's first step, and runs the handler.</summary>
static class Router
{
    public static Reply Dispatch(Request request, Store store, DateTime now)
    {
        var route = Match(request.Method, request.Segments);
        if (route is null)
        {
            return Reply.NotFound();
        }
        var seconds = new DateTimeOffset(now, TimeSpan.Zero).ToUnixTimeSeconds();
        var auth = Authenticate(request, store, route.Auth, seconds);
        if (auth.Failed)
        {
            return Reply.Unauthorized();
        }
        return route.Handler(new Call(request, store, now, auth.User, auth.Token));
    }

    static Route? Match(string method, string[] segments) => (method, segments) switch
    {
        ("POST", ["api", "users"]) => new Route(AuthMode.None, UserHandlers.Register),
        ("POST", ["api", "users", "login"]) => new Route(AuthMode.None, UserHandlers.Login),
        ("GET", ["api", "user"]) => new Route(AuthMode.Required, UserHandlers.Current),
        ("GET", ["api", "profiles", _]) => new Route(AuthMode.Optional, ProfileHandlers.Get),
        ("POST", ["api", "profiles", _, "follow"]) => new Route(AuthMode.Required, ProfileHandlers.Follow),
        ("DELETE", ["api", "profiles", _, "follow"]) => new Route(AuthMode.Required, ProfileHandlers.Unfollow),
        ("POST", ["api", "articles"]) => new Route(AuthMode.Required, ArticleHandlers.Create),
        ("GET", ["api", "articles"]) => new Route(AuthMode.Optional, ArticleHandlers.List),
        ("GET", ["api", "articles", _]) => new Route(AuthMode.Optional, ArticleHandlers.Get),
        ("PUT", ["api", "articles", _]) => new Route(AuthMode.Required, ArticleHandlers.Update),
        ("DELETE", ["api", "articles", _]) => new Route(AuthMode.Required, ArticleHandlers.Delete),
        ("GET", ["api", "tags"]) => new Route(AuthMode.None, ArticleHandlers.Tags),
        ("POST", ["api", "articles", _, "comments"]) => new Route(AuthMode.Required, CommentHandlers.Create),
        ("GET", ["api", "articles", _, "comments"]) => new Route(AuthMode.Optional, CommentHandlers.List),
        ("DELETE", ["api", "articles", _, "comments", _]) => new Route(AuthMode.Required, CommentHandlers.Delete),
        _ => null,
    };

    readonly record struct AuthResult(bool Failed, User? User, string? Token);

    static AuthResult Authenticate(Request request, Store store, AuthMode mode, long nowSeconds)
    {
        if (mode == AuthMode.None)
        {
            return new AuthResult(false, null, null);
        }
        var header = request.Authorization;
        if (header is null)
        {
            return new AuthResult(mode == AuthMode.Required, null, null);
        }
        var user = UserForHeader(header, store, nowSeconds);
        return user is null ? new AuthResult(true, null, null) : new AuthResult(false, user, header[6..]);
    }

    /// <summary>R8 and R7: the six characters "Token ", then a valid token that names an existing user.</summary>
    static User? UserForHeader(string header, Store store, long nowSeconds)
    {
        if (!header.StartsWith("Token ", StringComparison.Ordinal))
        {
            return null;
        }
        var subject = Jwt.Verify(header[6..], nowSeconds);
        if (subject is null)
        {
            return null;
        }
        return store.UsersByName.GetValueOrDefault(subject);
    }
}
