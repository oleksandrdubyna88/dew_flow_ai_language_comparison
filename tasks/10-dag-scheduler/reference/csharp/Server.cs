using System.Net;
using System.Net.Sockets;

namespace App;

/// <summary>
/// The TCP side: one accept loop and one async task per connection (never a thread per connection), plus, in real
/// mode, one loop that wakes at the next due instant. A failure on a connection ends that connection only (R5).
/// </summary>
sealed class Server
{
    const int FlushThreshold = 64 * 1024;
    const int MaxWaitMs = 60_000;

    enum Step
    {
        NeedMore,
        Handled,
        Drop,
    }

    readonly Scheduler scheduler;
    readonly TcpListener listener;

    public Server(Scheduler scheduler, int port)
    {
        this.scheduler = scheduler;
        listener = new TcpListener(IPAddress.Loopback, port);
    }

    /// <summary>R4: once this returns, the port accepts connections.</summary>
    public void Start() => listener.Start(256);

    public void Close() => listener.Stop();

    public async Task AcceptLoopAsync()
    {
        while (true)
        {
            Socket? socket = await TryAcceptAsync();
            if (socket is not null)
            {
                _ = ServeAsync(socket);
            }
        }
    }

    async Task<Socket?> TryAcceptAsync()
    {
        try
        {
            return await listener.AcceptSocketAsync();
        }
        catch (ObjectDisposedException)
        {
            await Task.Delay(Timeout.Infinite);
            return null;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("accept failed: " + e.Message);
            await Task.Delay(50);
            return null;
        }
    }

    /// <summary>Real mode only: sleeps until the next due instant (or until a request changes what is due), then processes it.</summary>
    public async Task RealTimeLoopAsync()
    {
        while (true)
        {
            try
            {
                long delay = scheduler.CatchUpAndDelayToNext();
                long wait = delay < 0 ? MaxWaitMs : Math.Min(delay, MaxWaitMs);
                await scheduler.WaitForWakeAsync(TimeSpan.FromMilliseconds(wait), CancellationToken.None);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("clock loop: " + e.Message);
                await Task.Delay(10);
            }
        }
    }

    // ---------------------------------------------------------------- one connection

    async Task ServeAsync(Socket socket)
    {
        try
        {
            socket.NoDelay = true;
            using var stream = new NetworkStream(socket, ownsSocket: true);
            await PumpAsync(stream);
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
        {
            // The client went away (R5): drop this connection and its unfinished input.
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("connection dropped: " + e);
        }
    }

    async Task PumpAsync(NetworkStream stream)
    {
        var input = new LineBuffer();
        var output = new ByteSink();
        while (true)
        {
            int read = await stream.ReadAsync(input.FreeSpace());
            if (read == 0)
            {
                return;
            }
            input.Commit(read);
            bool keep = await ProcessLinesAsync(stream, input, output);
            await FlushAsync(stream, output);
            if (!keep)
            {
                return;
            }
        }
    }

    /// <summary>Answers every complete line in the buffer, in order. False when the connection must be dropped.</summary>
    async Task<bool> ProcessLinesAsync(NetworkStream stream, LineBuffer input, ByteSink output)
    {
        while (true)
        {
            Step step = HandleNextLine(input, output);
            if (step == Step.NeedMore)
            {
                return !input.IsOverlong;
            }
            if (step == Step.Drop)
            {
                return false;
            }
            if (output.Length >= FlushThreshold)
            {
                await FlushAsync(stream, output);
            }
        }
    }

    Step HandleNextLine(LineBuffer input, ByteSink output)
    {
        if (!input.TryTakeLine(out ReadOnlySpan<byte> line))
        {
            return Step.NeedMore;
        }
        Request? request = RequestParser.TryParse(line);
        if (request is null)
        {
            return Step.Drop;
        }
        if (request.Cmd == Cmd.Submit)
        {
            request.Plan = SubmitPlan.Build(request);
        }
        return scheduler.Handle(request, output) ? Step.Handled : Step.Drop;
    }

    static async Task FlushAsync(NetworkStream stream, ByteSink output)
    {
        if (output.Length == 0)
        {
            return;
        }
        await stream.WriteAsync(output.Memory);
        output.Clear();
    }
}
