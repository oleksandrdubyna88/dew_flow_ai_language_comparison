using System.Runtime.InteropServices;

namespace App;

// Reads events from standard input and writes the output lines to standard output.
// All state changes happen under one gate, so the flush of a SIGTERM never overlaps a line.
internal sealed class Host
{
    private const int ReadBufferSize = 1 << 16;
    private const byte LineFeed = (byte)'\n';

    private readonly object _gate = new();
    private readonly Stream _input;
    private readonly OutputBuffer _output;
    private readonly StreamProcessor _processor;
    private readonly ParsedEvent _event = new();
    private bool _finished;

    public Host(Stream input, Stream output)
    {
        _input = input;
        _output = new OutputBuffer(output);
        _processor = new StreamProcessor(_output);
    }

    public void WriteReady()
    {
        lock (_gate)
        {
            _processor.WriteReady();
            _output.Flush();
        }
    }

    // Reads until the end of input, then performs the flush (R5).
    public void ReadAll()
    {
        var buffer = new byte[ReadBufferSize];
        var carry = 0;
        var skipping = false;
        while (true)
        {
            var read = ReadSome(buffer, carry);
            if (read <= 0) break;
            lock (_gate)
            {
                if (_finished) return;
                carry = Consume(buffer, carry + read, ref skipping);
                _output.Flush();
            }
        }
        Finish();
    }

    // The flush of R15, once, by whichever of end of input and SIGTERM comes first.
    public void Finish()
    {
        lock (_gate)
        {
            if (_finished) return;
            _finished = true;
            _processor.Flush();
            _output.Flush();
        }
    }

    private int ReadSome(byte[] buffer, int carry)
    {
        try
        {
            return _input.Read(buffer, carry, buffer.Length - carry);
        }
        catch (IOException)
        {
            return 0; // a broken input counts as its end
        }
    }

    // Processes every complete line in buffer[0..length); returns the bytes of the partial line kept at the front.
    private int Consume(byte[] buffer, int length, ref bool skipping)
    {
        var pos = 0;
        if (skipping)
        {
            // Only reached by a line longer than the buffer (R18: not in any test): drop it up to its line feed.
            var lf = buffer.AsSpan(0, length).IndexOf(LineFeed);
            if (lf < 0) return 0;
            pos = lf + 1;
            skipping = false;
        }
        while (pos < length)
        {
            var lf = buffer.AsSpan(pos, length - pos).IndexOf(LineFeed);
            if (lf < 0) break;
            ProcessLine(buffer.AsSpan(pos, lf));
            pos += lf + 1;
        }
        return KeepPartial(buffer, pos, length, ref skipping);
    }

    private static int KeepPartial(byte[] buffer, int pos, int length, ref bool skipping)
    {
        var rest = length - pos;
        if (rest >= buffer.Length)
        {
            skipping = true;
            return 0;
        }
        if (pos > 0 && rest > 0) Buffer.BlockCopy(buffer, pos, buffer, 0, rest);
        return rest;
    }

    private void ProcessLine(ReadOnlySpan<byte> line)
    {
        if (!EventParser.TryParse(line, _event)) return; // malformed input is unspecified (R18)
        _processor.Handle(_event);
    }
}

internal static class Program
{
    private static int Main()
    {
        var host = new Host(Console.OpenStandardInput(), Console.OpenStandardOutput());
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => OnTerminate(host, context));
        try
        {
            host.WriteReady();
            host.ReadAll();
            return 0;
        }
        catch (IOException)
        {
            return 1; // standard output is gone: nobody is left to read the lines
        }
    }

    // SIGTERM (R6): the same flush as at the end of input, then exit 0. The runtime thread that
    // runs this handler is not the reading thread, which may sit in a blocking read.
    private static void OnTerminate(Host host, PosixSignalContext context)
    {
        context.Cancel = true;
        var status = 0;
        try
        {
            host.Finish();
        }
        catch (IOException)
        {
            status = 1;
        }
        Environment.Exit(status);
    }
}
