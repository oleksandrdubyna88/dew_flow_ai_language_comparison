using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;

namespace App;

static class Program
{
    const int MaxBodyBytes = 64 * 1024; // R35 says 8 192; a larger body is refused rather than buffered
    const string JsonType = "application/json; charset=utf-8";

    static readonly Engine Engine = new();
    // kept for the life of the program so that the GC cannot free the registration
    static PosixSignalRegistration? termRegistration;

    static async Task<int> Main()
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

        int port = ReadPort();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.AddServerHeader = false;
            // R12: an idle connection stays open for the client's next request. Not Timeout.InfiniteTimeSpan:
            // with it Kestrel closed busy connections at once (a tick overflow); a test lasts at most 600 s.
            o.Limits.KeepAliveTimeout = TimeSpan.FromDays(1);
            o.ListenAnyIP(port);
        });
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(2));

        var app = builder.Build();
        app.Run(Handle);
        InstallStopHandlers(app);
        await app.RunAsync();
        return 0;
    }

    static int ReadPort()
    {
        string? text = Environment.GetEnvironmentVariable("PORT");
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is > 0 and < 65536)
            return port;
        throw new InvalidOperationException("PORT is not a port number");
    }

    // R11: on SIGTERM stop the host (idle keep-alive connections are closed by Kestrel); if the stop
    // has not finished after 3 seconds, leave with status 0 anyway.
    static void InstallStopHandlers(WebApplication app)
    {
        var lifetime = app.Lifetime;
        lifetime.ApplicationStopping.Register(() =>
        {
            var timer = new Thread(() =>
            {
                Thread.Sleep(3000);
                Environment.Exit(0);
            }) { IsBackground = true };
            timer.Start();
        });
        termRegistration = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx =>
        {
            ctx.Cancel = true;
            lifetime.StopApplication();
        });
    }

    // ---- routing ----

    static async Task Handle(HttpContext ctx)
    {
        try
        {
            Reply reply = await Route(ctx);
            await Send(ctx, reply);
        }
        catch (Exception) when (!ctx.RequestAborted.IsCancellationRequested)
        {
            // an error in one request never ends the program
            await TrySend(ctx, new Reply(500, JsonOut.Error("internal", null)));
        }
        catch (Exception)
        {
            // the client went away; nothing to answer
        }
    }

    static async Task<Reply> Route(HttpContext ctx)
    {
        string method = ctx.Request.Method;
        string path = RawPath(ctx);
        if (method == "POST" && path == "/rules") return await PostRule(ctx);
        if (method == "GET" && path.StartsWith("/objects/", StringComparison.Ordinal))
            return Engine.ReadObject(path.Substring("/objects/".Length));
        if (method == "GET" && path.StartsWith("/rules/", StringComparison.Ordinal))
            return Engine.ReadRule(path.Substring("/rules/".Length));
        return new Reply(404, JsonOut.Error("not-found", null));
    }

    // The request target as the client wrote it, without the query. Request.Path has dot segments
    // removed and percent escapes decoded (so `/objects/..` would become `/`); names are matched as written (R16).
    static string RawPath(HttpContext ctx)
    {
        string target = ctx.Features.Get<IHttpRequestFeature>()?.RawTarget ?? ctx.Request.Path.Value ?? "";
        int query = target.IndexOf('?');
        return query < 0 ? target : target.Substring(0, query);
    }

    static async Task<Reply> PostRule(HttpContext ctx)
    {
        byte[]? body = await ReadBody(ctx);
        if (body is null) return new Reply(413, JsonOut.Error("too-large", null));
        try
        {
            using var doc = JsonDocument.Parse(body);
            JsonElement[]? steps = ReadSteps(doc.RootElement);
            if (steps is null) return BadBody();
            return Engine.Evaluate(steps);
        }
        catch (JsonException)
        {
            return BadBody();
        }
    }

    // R17 (outside it nothing is tested, R30): {"steps": [one or more]}
    static JsonElement[]? ReadSteps(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (!root.TryGetProperty("steps", out var steps)) return null;
        if (steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() == 0) return null;
        return steps.EnumerateArray().ToArray();
    }

    static Reply BadBody() => new(400, JsonOut.Error("argument", null));

    // null when the body is longer than MaxBodyBytes
    static async Task<byte[]?> ReadBody(HttpContext ctx)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[4096];
        int n;
        while ((n = await ctx.Request.Body.ReadAsync(buffer)) > 0)
        {
            if (ms.Length + n > MaxBodyBytes) return null;
            ms.Write(buffer, 0, n);
        }
        return ms.ToArray();
    }

    // ---- reply ----

    static async Task Send(HttpContext ctx, Reply reply)
    {
        ctx.Response.StatusCode = reply.Status;
        ctx.Response.ContentType = JsonType;
        ctx.Response.ContentLength = reply.Body.Length;
        await ctx.Response.Body.WriteAsync(reply.Body);
    }

    static async Task TrySend(HttpContext ctx, Reply reply)
    {
        try
        {
            if (!ctx.Response.HasStarted) await Send(ctx, reply);
        }
        catch (Exception)
        {
            // nothing more can be done for this request
        }
    }
}
