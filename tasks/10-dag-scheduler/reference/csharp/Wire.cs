using System.Globalization;

namespace App;

/// <summary>A growing byte buffer that replies are written into by hand.</summary>
sealed class ByteSink
{
    const int InitialSize = 1024;
    const int MaxKept = 256 * 1024;

    byte[] buffer = new byte[InitialSize];
    int length;

    public int Length => length;
    public ReadOnlyMemory<byte> Memory => buffer.AsMemory(0, length);
    public ReadOnlySpan<byte> Span => buffer.AsSpan(0, length);

    /// <summary>Empties the sink; a buffer that grew large is dropped so an idle connection stays small.</summary>
    public void Clear()
    {
        length = 0;
        if (buffer.Length > MaxKept)
        {
            buffer = new byte[InitialSize];
        }
    }

    void Reserve(int extra)
    {
        if (buffer.Length - length >= extra)
        {
            return;
        }
        int size = Math.Max(buffer.Length * 2, length + extra);
        Array.Resize(ref buffer, size);
    }

    public void Append(ReadOnlySpan<byte> bytes)
    {
        Reserve(bytes.Length);
        bytes.CopyTo(buffer.AsSpan(length));
        length += bytes.Length;
    }

    public void Append(long value)
    {
        Reserve(20);
        value.TryFormat(buffer.AsSpan(length), out int written, default, CultureInfo.InvariantCulture);
        length += written;
    }

    /// <summary>Writes an id: R9 allows only ASCII characters without escapes, so each char is one byte.</summary>
    public void AppendId(string id)
    {
        Reserve(id.Length);
        foreach (char c in id)
        {
            buffer[length++] = (byte)c;
        }
    }
}

/// <summary>The bytes of every reply (R10) and of the report object (R26), written in their fixed member order.</summary>
static class Wire
{
    public static void Done(ByteSink sink) => sink.Append("{\"ok\":true}\n"u8);

    public static void Time(ByteSink sink, long now)
    {
        sink.Append("{\"ok\":true,\"now\":"u8);
        sink.Append(now);
        sink.Append("}\n"u8);
    }

    public static void Error(ByteSink sink, string code)
    {
        sink.Append("{\"ok\":false,\"error\":\""u8);
        sink.AppendId(code);
        sink.Append("\"}\n"u8);
    }

    public static void Report(ByteSink sink, Dag dag, long now)
    {
        sink.Append("{\"ok\":true,\"report\":"u8);
        ReportObject(sink, dag, now);
        sink.Append("}\n"u8);
    }

    public static void ReportObject(ByteSink sink, Dag dag, long now)
    {
        sink.Append("{\"dag\":\""u8);
        sink.AppendId(dag.Id);
        sink.Append("\",\"now\":"u8);
        sink.Append(now);
        sink.Append(dag.IsDone ? ",\"done\":true,\"jobs\":["u8 : ",\"done\":false,\"jobs\":["u8);
        Job[] jobs = dag.Jobs;
        for (int i = 0; i < jobs.Length; i++)
        {
            if (i > 0)
            {
                sink.Append(","u8);
            }
            WriteJob(sink, jobs[i]);
        }
        sink.Append("]}"u8);
    }

    static void WriteJob(ByteSink sink, Job job)
    {
        sink.Append("{\"id\":\""u8);
        sink.AppendId(job.Id);
        sink.Append("\",\"state\":\""u8);
        sink.Append(StateName(job.State));
        sink.Append("\",\"attempts\":["u8);
        for (int i = 0; i < job.AttemptCount; i++)
        {
            if (i > 0)
            {
                sink.Append(","u8);
            }
            WriteAttempt(sink, i + 1, job.Attempts[i]);
        }
        sink.Append("]}"u8);
    }

    static void WriteAttempt(ByteSink sink, int n, in Attempt attempt)
    {
        sink.Append("{\"n\":"u8);
        sink.Append(n);
        sink.Append(",\"start\":"u8);
        sink.Append(attempt.Start);
        if (attempt.Result == AttemptResult.Running)
        {
            sink.Append(",\"end\":null,\"result\":null}"u8);
            return;
        }
        sink.Append(",\"end\":"u8);
        sink.Append(attempt.End);
        sink.Append(",\"result\":\""u8);
        sink.Append(ResultName(attempt.Result));
        sink.Append("\"}"u8);
    }

    static ReadOnlySpan<byte> StateName(JobState state) => state switch
    {
        JobState.Pending => "pending"u8,
        JobState.Ready => "ready"u8,
        JobState.Running => "running"u8,
        JobState.Backoff => "backoff"u8,
        JobState.Succeeded => "succeeded"u8,
        JobState.Failed => "failed"u8,
        JobState.Skipped => "skipped"u8,
        _ => "cancelled"u8,
    };

    static ReadOnlySpan<byte> ResultName(AttemptResult result) => result switch
    {
        AttemptResult.Ok => "ok"u8,
        AttemptResult.Fail => "fail"u8,
        AttemptResult.Timeout => "timeout"u8,
        _ => "cancelled"u8,
    };
}
