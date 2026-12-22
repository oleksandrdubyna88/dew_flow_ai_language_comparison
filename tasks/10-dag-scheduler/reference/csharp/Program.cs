using System.Globalization;
using System.Runtime.InteropServices;

namespace App;

static class Program
{
    static async Task<int> Main()
    {
        int? port = ReadInt("PORT");
        if (port is null)
        {
            Console.Error.WriteLine("PORT is not set to a number");
            return 2;
        }
        int slots = ReadInt("SLOTS") ?? 1;
        bool real = Environment.GetEnvironmentVariable("CLOCK") == "real";

        var scheduler = new Scheduler(Math.Max(1, slots), real);
        var server = new Server(scheduler, port.Value);
        var stopRequested = new TaskCompletionSource();
        using var termHandler = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx => OnSignal(ctx, stopRequested));
        using var intHandler = PosixSignalRegistration.Create(PosixSignal.SIGINT, ctx => OnSignal(ctx, stopRequested));

        try
        {
            server.Start();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("cannot listen on port " + port.Value + ": " + e.Message);
            return 1;
        }
        scheduler.StartClock();
        _ = server.AcceptLoopAsync();
        if (real)
        {
            _ = server.RealTimeLoopAsync();
        }

        await stopRequested.Task;
        return Stop(scheduler, server);
    }

    static void OnSignal(PosixSignalContext context, TaskCompletionSource stopRequested)
    {
        context.Cancel = true;
        stopRequested.TrySetResult();
    }

    /// <summary>R7: cancel everything at once, write the report lines, then leave. Open connections end with the process.</summary>
    static int Stop(Scheduler scheduler, Server server)
    {
        try
        {
            using Stream stdout = Console.OpenStandardOutput();
            scheduler.Stop(stdout);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("writing the reports failed: " + e.Message);
        }
        server.Close();
        return 0;
    }

    static int? ReadInt(string name)
    {
        string? text = Environment.GetEnvironmentVariable(name);
        bool ok = int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value);
        return ok ? value : null;
    }
}
