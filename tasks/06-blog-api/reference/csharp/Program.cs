using System.Globalization;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace App;

public static class Program
{
    public static async Task Main()
    {
        // The box's culture is de_DE; every number and date here is written with the invariant one.
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

        var app = Build(Settings.Port);
        app.Run(Http.Handle);
        // SIGTERM: the host stops accepting, closes idle connections and returns; the exit status is 0 (R16).
        await app.RunAsync();
    }

    static WebApplication Build(int port)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 1 << 20;
            // R18: the service keeps a connection open for the client's next request. Kestrel closes an idle
            // connection at once for Timeout.InfiniteTimeSpan or TimeSpan.MaxValue (checked), so use a long finite time.
            options.Limits.KeepAliveTimeout = TimeSpan.FromDays(365);
            options.ListenAnyIP(port, listen => listen.Protocols = HttpProtocols.Http1);
        });
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(1));
        return builder.Build();
    }
}
