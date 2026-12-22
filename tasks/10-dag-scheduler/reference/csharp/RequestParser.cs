using System.Text.Json;

namespace App;

/// <summary>
/// Reads one request line (R9, R11, R16) with Utf8JsonReader. A line that does not have the shape of a request
/// is refused: R27 says such input never occurs, so the caller just drops that connection.
/// </summary>
static class RequestParser
{
    static readonly bool[] OkOnly = { true };
    static readonly bool[] FailOnly = { false };

    [Flags]
    enum Seen
    {
        None = 0,
        Cmd = 1,
        Dag = 2,
        Ms = 4,
        Backoff = 8,
        Jobs = 16,
    }

    public static Request? TryParse(ReadOnlySpan<byte> line)
    {
        try
        {
            var reader = new Utf8JsonReader(line, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow });
            return ReadRequest(ref reader);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            return null;
        }
    }

    static Request? ReadRequest(ref Utf8JsonReader reader)
    {
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return null;
        }
        var request = new Request();
        var seen = Seen.None;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            Seen member = ReadRequestMember(ref reader, request);
            if (member == Seen.None)
            {
                return null;
            }
            seen |= member;
        }
        if (reader.TokenType != JsonTokenType.EndObject)
        {
            return null;
        }
        return HasAllMembers(request.Cmd, seen) ? request : null;
    }

    static bool HasAllMembers(Cmd cmd, Seen seen)
    {
        Seen need = cmd switch
        {
            Cmd.Submit => Seen.Cmd | Seen.Dag | Seen.Backoff | Seen.Jobs,
            Cmd.Tick => Seen.Cmd | Seen.Ms,
            _ => Seen.Cmd | Seen.Dag,
        };
        return (seen & need) == need;
    }

    /// <summary>Reads one member (the reader is on its name) and says which member it was, or None when it is no member of a request.</summary>
    static Seen ReadRequestMember(ref Utf8JsonReader reader, Request request)
    {
        Seen which = NameOf(ref reader);
        if (which == Seen.None || !reader.Read())
        {
            return Seen.None;
        }
        bool good = which switch
        {
            Seen.Cmd => ReadCmd(ref reader, request),
            Seen.Dag => ReadString(ref reader, out request.DagId),
            Seen.Ms => ReadCount(ref reader, out request.Ms),
            Seen.Backoff => ReadBackoff(ref reader, request),
            _ => ReadJobs(ref reader, request),
        };
        return good ? which : Seen.None;
    }

    static Seen NameOf(ref Utf8JsonReader reader)
    {
        if (reader.ValueTextEquals("cmd"u8)) return Seen.Cmd;
        if (reader.ValueTextEquals("dag"u8)) return Seen.Dag;
        if (reader.ValueTextEquals("ms"u8)) return Seen.Ms;
        if (reader.ValueTextEquals("backoff"u8)) return Seen.Backoff;
        if (reader.ValueTextEquals("jobs"u8)) return Seen.Jobs;
        return Seen.None;
    }

    static bool ReadCmd(ref Utf8JsonReader reader, Request request)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            return false;
        }
        if (reader.ValueTextEquals("submit"u8)) request.Cmd = Cmd.Submit;
        else if (reader.ValueTextEquals("tick"u8)) request.Cmd = Cmd.Tick;
        else if (reader.ValueTextEquals("cancel"u8)) request.Cmd = Cmd.Cancel;
        else if (reader.ValueTextEquals("report"u8)) request.Cmd = Cmd.Report;
        else return false;
        return true;
    }

    static bool ReadString(ref Utf8JsonReader reader, out string value)
    {
        value = "";
        if (reader.TokenType != JsonTokenType.String)
        {
            return false;
        }
        value = reader.GetString() ?? "";
        return true;
    }

    static bool ReadCount(ref Utf8JsonReader reader, out long value)
    {
        value = 0;
        if (reader.TokenType != JsonTokenType.Number)
        {
            return false;
        }
        value = reader.GetInt64();
        return value >= 0;
    }

    static bool ReadBackoff(ref Utf8JsonReader reader, Request request)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            return false;
        }
        int found = 0;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            bool isBase = reader.ValueTextEquals("base"u8);
            if (!isBase && !reader.ValueTextEquals("cap"u8))
            {
                return false;
            }
            if (!reader.Read())
            {
                return false;
            }
            bool good = isBase
                ? ReadCount(ref reader, out request.BackoffBase)
                : ReadCount(ref reader, out request.BackoffCap);
            if (!good)
            {
                return false;
            }
            found++;
        }
        return found == 2 && reader.TokenType == JsonTokenType.EndObject;
    }

    static bool ReadJobs(ref Utf8JsonReader reader, Request request)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            return false;
        }
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            JobSpec? job = ReadJob(ref reader);
            if (job is null)
            {
                return false;
            }
            request.Jobs.Add(job);
        }
        return reader.TokenType == JsonTokenType.EndArray;
    }

    static JobSpec? ReadJob(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            return null;
        }
        var job = new JobSpec();
        int found = 0;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (!ReadJobMember(ref reader, job))
            {
                return null;
            }
            found++;
        }
        bool complete = found == 6 && reader.TokenType == JsonTokenType.EndObject && job.Results.Length > 0;
        return complete ? job : null;
    }

    static bool ReadJobMember(ref Utf8JsonReader reader, JobSpec job)
    {
        string? name = reader.GetString();
        if (name is null || !reader.Read())
        {
            return false;
        }
        switch (name)
        {
            case "id": return ReadString(ref reader, out job.Id);
            case "deps": return ReadStringArray(ref reader, out job.Deps);
            case "duration": return ReadCount(ref reader, out job.Duration);
            case "timeout": return ReadCount(ref reader, out job.Timeout);
            case "retries": return ReadRetries(ref reader, job);
            case "results": return ReadResults(ref reader, job);
            default: return false;
        }
    }

    static bool ReadRetries(ref Utf8JsonReader reader, JobSpec job)
    {
        if (!ReadCount(ref reader, out long retries))
        {
            return false;
        }
        job.Retries = (int)Math.Min(retries, int.MaxValue);
        return true;
    }

    static bool ReadStringArray(ref Utf8JsonReader reader, out string[] values)
    {
        values = Array.Empty<string>();
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            return false;
        }
        var list = new List<string>();
        while (reader.Read() && reader.TokenType == JsonTokenType.String)
        {
            list.Add(reader.GetString() ?? "");
        }
        if (reader.TokenType != JsonTokenType.EndArray)
        {
            return false;
        }
        values = list.Count == 0 ? Array.Empty<string>() : list.ToArray();
        return true;
    }

    static bool ReadResults(ref Utf8JsonReader reader, JobSpec job)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            return false;
        }
        var list = new List<bool>();
        while (reader.Read() && reader.TokenType == JsonTokenType.String)
        {
            if (reader.ValueTextEquals("ok"u8)) list.Add(true);
            else if (reader.ValueTextEquals("fail"u8)) list.Add(false);
            else return false;
        }
        if (reader.TokenType != JsonTokenType.EndArray)
        {
            return false;
        }
        job.Results = Shared(list);
        return true;
    }

    /// <summary>Most jobs have a single result; those share one static array instead of each holding its own.</summary>
    static bool[] Shared(List<bool> list)
    {
        if (list.Count == 1)
        {
            return list[0] ? OkOnly : FailOnly;
        }
        return list.ToArray();
    }
}
