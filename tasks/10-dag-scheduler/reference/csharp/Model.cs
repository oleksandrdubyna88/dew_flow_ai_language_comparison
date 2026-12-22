namespace App;

enum JobState : byte
{
    Pending,
    Ready,
    Running,
    Backoff,
    // The four final states come last: IsFinal relies on the order.
    Succeeded,
    Failed,
    Skipped,
    Cancelled,
}

enum AttemptResult : byte
{
    Running,
    Ok,
    Fail,
    Timeout,
    Cancelled,
}

struct Attempt
{
    public long Start;
    public long End;
    public AttemptResult Result;
}

/// <summary>One job of an accepted DAG. All fields are touched only under the scheduler's lock.</summary>
sealed class Job
{
    public readonly string Id;
    public readonly Dag Dag;
    public readonly int Pos;
    public readonly long Duration;
    public readonly long Timeout;
    public readonly int Retries;
    public readonly bool[] Results;

    public int PendingDeps;
    public JobState State;
    public long ReadyAt;
    public Attempt[] Attempts = Array.Empty<Attempt>();
    public int AttemptCount;

    public Job(string id, Dag dag, int pos, JobSpec spec)
    {
        Id = id;
        Dag = dag;
        Pos = pos;
        Duration = spec.Duration;
        Timeout = spec.Timeout;
        Retries = spec.Retries;
        Results = spec.Results;
    }

    public bool IsFinal => State >= JobState.Succeeded;

    /// <summary>R17: a positive timeout below the duration ends every attempt as a timeout.</summary>
    public bool TimesOut => Timeout > 0 && Timeout < Duration;

    public long RunLength => TimesOut ? Timeout : Duration;

    public ref Attempt Current => ref Attempts[AttemptCount - 1];

    /// <summary>R16: the n-th outcome (n from 1) is the n-th result, or the last one past the end.</summary>
    public bool OutcomeIsOk(int n) => Results[Math.Min(n, Results.Length) - 1];

    public void BeginAttempt(long start)
    {
        if (AttemptCount == Attempts.Length)
        {
            Array.Resize(ref Attempts, Math.Max(1, Attempts.Length * 2));
        }
        Attempts[AttemptCount++] = new Attempt { Start = start, End = 0, Result = AttemptResult.Running };
    }
}

/// <summary>
/// An accepted DAG. The graph (who depends on whom) is kept as two flat int arrays and freed as soon as every
/// job is final, so a finished DAG costs only its jobs and their attempts.
/// </summary>
sealed class Dag
{
    public readonly string Id;
    public readonly long BackoffBase;
    public readonly long BackoffCap;
    public int Seq;
    public Job[] Jobs = Array.Empty<Job>();
    public int FinalCount;

    int[]? depStart;
    int[]? dependents;

    public Dag(string id, long backoffBase, long backoffCap)
    {
        Id = id;
        BackoffBase = backoffBase;
        BackoffCap = backoffCap;
    }

    public bool IsDone => FinalCount == Jobs.Length;

    public void SetGraph(int[] starts, int[] flat)
    {
        depStart = starts;
        dependents = flat;
    }

    public void ReleaseGraph()
    {
        depStart = null;
        dependents = null;
    }

    /// <summary>The positions of the jobs that depend on the job at <paramref name="pos"/>.</summary>
    public ReadOnlySpan<int> DependentsOf(int pos)
    {
        if (depStart is null || dependents is null)
        {
            return default;
        }
        return dependents.AsSpan(depStart[pos], depStart[pos + 1] - depStart[pos]);
    }
}

/// <summary>The decoded form of one job object of a submit request, before the DAG is built.</summary>
sealed class JobSpec
{
    public string Id = "";
    public string[] Deps = Array.Empty<string>();
    public long Duration;
    public long Timeout;
    public int Retries;
    public bool[] Results = Array.Empty<bool>();
}

enum Cmd
{
    Submit,
    Tick,
    Cancel,
    Report,
}

sealed class Request
{
    public Cmd Cmd;
    public string DagId = "";
    public long Ms;
    public long BackoffBase;
    public long BackoffCap;
    public List<JobSpec> Jobs = new();
    public SubmitPlan? Plan;
}
