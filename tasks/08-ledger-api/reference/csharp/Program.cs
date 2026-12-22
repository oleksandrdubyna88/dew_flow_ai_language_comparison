using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace App;

internal static partial class Program
{
    private const string JsonType = "application/json; charset=utf-8";

    private static readonly Ledger Ledger = new();

    // R8: 1 to 64 characters from A-Z a-z 0-9 . _ ~ -   (\z: a trailing newline is not part of a key)
    [GeneratedRegex(@"^[A-Za-z0-9._~\-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyGrammar();

    public static async Task<int> Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

        if (!int.TryParse(Environment.GetEnvironmentVariable("PORT"), NumberStyles.None, CultureInfo.InvariantCulture, out int port)
            || port is < 1 or > 65535)
        {
            Console.Error.WriteLine("PORT must hold a TCP port number");
            return 2;
        }

        WebApplication app = Build(args, port);
        app.Run(HandleAsync);
        // SIGTERM: the host stops accepting, closes idle connections, waits briefly for running requests, returns here.
        await app.RunAsync();
        return 0;
    }

    private static WebApplication Build(string[] args, int port)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(args);
        builder.Logging.ClearProviders();
        // R13: exit within 5 s of SIGTERM even if a client holds a connection open.
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(2));
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.AddServerHeader = false;
            // R14: an idle connection stays open for the client's next request. A long finite value, because
            // Timeout.InfiniteTimeSpan made Kestrel close idle connections at once (checked).
            o.Limits.KeepAliveTimeout = TimeSpan.FromDays(1);
            o.Listen(IPAddress.Any, port, listen => listen.Protocols = HttpProtocols.Http1);
        });
        return builder.Build();
    }

    // One request. Whatever goes wrong here ends this request only (R14: the program never stops for one client).
    private static async Task HandleAsync(HttpContext ctx)
    {
        try
        {
            RequestBody body = await RequestBody.ReadAsync(ctx.Request, ctx.RequestAborted);
            if (body.CloseAfterReply)
            {
                ctx.Response.Headers.Connection = "close";
            }
            Reply reply = body.TooLarge ? Replies.PayloadTooLarge : Route(ctx.Request, body.Bytes);
            await WriteAsync(ctx, reply);
        }
        catch (OperationCanceledException)
        {
            // The client went away or the host is stopping: there is nobody to answer.
        }
        catch (Microsoft.AspNetCore.Http.BadHttpRequestException)
        {
            throw; // Kestrel answers a malformed request with its own 400 and ends the connection.
        }
        catch (Exception)
        {
            // Every other failure still gets a reply (a broken connection makes the write fail harmlessly).
            await TryWriteInternalErrorAsync(ctx);
        }
    }

    private static Reply Route(HttpRequest request, byte[] body)
    {
        string path = request.Path.Value ?? "";
        bool isPost = HttpMethods.IsPost(request.Method);
        bool isGet = HttpMethods.IsGet(request.Method);
        if (isPost && path == "/accounts")
        {
            return Ledger.CreateAccount(body);
        }
        if (isPost && path == "/transfers")
        {
            return PostTransfer(request, body);
        }
        if (isGet && path == "/fees")
        {
            return Ledger.GetFees();
        }
        if (isGet && TryTail(path, "/accounts/", out string accountId))
        {
            return Ledger.GetAccount(accountId);
        }
        if (isGet && TryTail(path, "/transfers/", out string transferId))
        {
            return Ledger.GetTransfer(transferId);
        }
        return Replies.NotFound;
    }

    // R19: after 413, the key is checked (400) before anything in the body is looked at.
    private static Reply PostTransfer(HttpRequest request, byte[] body)
    {
        if (!TryReadKey(request, out string key))
        {
            return Replies.KeyMissing;
        }
        return Ledger.CreateTransfer(key, body);
    }

    private static bool TryReadKey(HttpRequest request, out string key)
    {
        key = "";
        var values = request.Headers["Idempotency-Key"];
        if (values.Count != 1 || values[0] is not { } value || !KeyGrammar().IsMatch(value))
        {
            return false;
        }
        key = value;
        return true;
    }

    private static bool TryTail(string path, string prefix, out string tail)
    {
        tail = "";
        if (!path.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }
        tail = path[prefix.Length..];
        return true;
    }

    private static async Task WriteAsync(HttpContext ctx, Reply reply)
    {
        HttpResponse response = ctx.Response;
        response.StatusCode = reply.Status;
        response.ContentType = JsonType;
        response.ContentLength = reply.Body.Length;
        await response.Body.WriteAsync(reply.Body, ctx.RequestAborted);
    }

    private static async Task TryWriteInternalErrorAsync(HttpContext ctx)
    {
        try
        {
            if (!ctx.Response.HasStarted)
            {
                await WriteAsync(ctx, Replies.Internal);
            }
        }
        catch (Exception)
        {
            // Nothing more can be done for this request.
        }
    }
}
