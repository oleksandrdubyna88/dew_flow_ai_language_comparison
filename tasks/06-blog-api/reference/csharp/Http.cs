using System.Text.Json;

namespace App;

/// <summary>What the service takes from one HTTP request.</summary>
sealed record Request(string Method, string[] Segments, string Query, string? Authorization, JsonDocument? Body);

/// <summary>Turns HTTP requests into <see cref="Router"/> calls and writes the replies.</summary>
static class Http
{
    static readonly Store Store = new();

    public static async Task Handle(HttpContext http)
    {
        try
        {
            using var body = await ReadBody(http);
            var request = ToRequest(http.Request, body);
            Reply reply;
            lock (Store.Gate)
            {
                reply = Respond(request);
            }
            await Write(http, reply);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or BadHttpRequestException)
        {
            // The client went away or sent a broken message: nothing to answer, nothing to stop.
            http.Abort();
        }
    }

    static Reply Respond(Request request)
    {
        try
        {
            return Router.Dispatch(request, Store, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"request failed: {ex.GetType().Name}: {ex.Message}");
            return Reply.Error(500, "internal error");
        }
    }

    static Request ToRequest(HttpRequest req, JsonDocument? body)
    {
        var segments = (req.Path.Value ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        var query = req.QueryString.Value ?? "";
        return new Request(req.Method, segments, query.TrimStart('?'), AuthorizationValue(req), body);
    }

    /// <summary>The single Authorization value; more than one header counts as another form (R8).</summary>
    static string? AuthorizationValue(HttpRequest req)
    {
        var values = req.Headers.Authorization;
        return values.Count switch
        {
            0 => null,
            1 => values[0],
            _ => "",
        };
    }

    static async Task<JsonDocument?> ReadBody(HttpContext http)
    {
        var req = http.Request;
        var hasBody = HttpMethods.IsPost(req.Method) || HttpMethods.IsPut(req.Method);
        if (!hasBody || req.ContentLength == 0)
        {
            return null;
        }
        try
        {
            return await JsonDocument.ParseAsync(req.Body, cancellationToken: http.RequestAborted);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static async Task Write(HttpContext http, Reply reply)
    {
        var res = http.Response;
        res.StatusCode = reply.Status;
        if (reply.Body is null)
        {
            return;
        }
        res.ContentType = "application/json; charset=utf-8";
        res.ContentLength = reply.Body.Length;
        await res.Body.WriteAsync(reply.Body, http.RequestAborted);
    }
}
