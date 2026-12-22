using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace App;

internal static class Program
{
    private const int Backlog = 1024;
    private const int SweepIntervalMs = 500;

    private static async Task<int> Main()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("PORT"), out int port) || port < 1 || port > 65535)
        {
            Console.Error.WriteLine("PORT must hold a TCP port number");
            return 2;
        }

        var store = new Store();
        using Socket listener = Listen(port);
        var stop = new TaskCompletionSource();
        using PosixSignalRegistration term = OnSignal(PosixSignal.SIGTERM, stop);
        using PosixSignalRegistration interrupt = OnSignal(PosixSignal.SIGINT, stop);

        _ = AcceptLoopAsync(listener, store);
        _ = SweepLoopAsync(store);
        await stop.Task;
        return 0;
    }

    private static PosixSignalRegistration OnSignal(PosixSignal signal, TaskCompletionSource stop)
    {
        return PosixSignalRegistration.Create(signal, context =>
        {
            context.Cancel = true;
            stop.TrySetResult();
        });
    }

    private static Socket Listen(int port)
    {
        var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        listener.Bind(new IPEndPoint(IPAddress.Any, port));
        listener.Listen(Backlog);
        return listener;
    }

    private static async Task AcceptLoopAsync(Socket listener, Store store)
    {
        while (true)
        {
            Socket client;
            try
            {
                client = await listener.AcceptAsync();
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(20);
                continue;
            }

            _ = Task.Run(() => Connection.ServeAsync(client, store));
        }
    }

    private static async Task SweepLoopAsync(Store store)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(SweepIntervalMs));
        while (await timer.WaitForNextTickAsync())
        {
            store.Sweep();
        }
    }
}
