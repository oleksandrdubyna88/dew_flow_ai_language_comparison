using System.Diagnostics;

namespace App;

/// <summary>
/// The one clock and the one set of DAGs (R25). Every public method takes the single lock, so a request is
/// processed whole and requests never interleave. In virtual mode time moves only in <c>tick</c>; in real mode
/// a monotonic stopwatch moves it and one background loop (see Server) wakes at the next due instant.
/// </summary>
sealed class Scheduler
{
    /// <summary>The ready queue order of R23: instant it became ready, then DAG sequence, then position.</summary>
    sealed class ReadyOrder : IComparer<Job>
    {
        public static readonly ReadyOrder Instance = new();

        public int Compare(Job? x, Job? y)
        {
            if (x is null || y is null)
            {
                return 0;
            }
            int byTime = x.ReadyAt.CompareTo(y.ReadyAt);
            if (byTime != 0)
            {
                return byTime;
            }
            int byDag = x.Dag.Seq.CompareTo(y.Dag.Seq);
            return byDag != 0 ? byDag : x.Pos.CompareTo(y.Pos);
        }
    }

    /// <summary>A due event. It is stale (and dropped) when the job has moved on since it was queued.</summary>
    readonly record struct Due(Job Job, int AttemptNo);

    readonly object gate = new();
    readonly int slots;
    readonly bool real;
    readonly Stopwatch watch = new();
    readonly SemaphoreSlim wake = new(0);

    readonly Dictionary<string, Dag> byId = new(StringComparer.Ordinal);
    readonly List<Dag> dags = new();
    readonly PriorityQueue<Job, Job> readyQueue = new(ReadyOrder.Instance);
    readonly PriorityQueue<Due, long> attemptEnds = new();
    readonly PriorityQueue<Due, long> backoffEnds = new();
    readonly Stack<Job> skipStack = new();

    long clock;
    int running;
    bool stopped;

    public Scheduler(int slots, bool real)
    {
        this.slots = slots;
        this.real = real;
    }

    /// <summary>R20: the clock is 0 now.</summary>
    public void StartClock() => watch.Start();

    // ---------------------------------------------------------------- requests

    /// <summary>Processes one request and appends its reply; false when the program is already stopping.</summary>
    public bool Handle(Request request, ByteSink reply)
    {
        lock (gate)
        {
            if (stopped)
            {
                return false;
            }
            SyncClock();
            switch (request.Cmd)
            {
                case Cmd.Submit: Submit(request, reply); break;
                case Cmd.Tick: Tick(request, reply); break;
                case Cmd.Cancel: Cancel(request, reply); break;
                default: Report(request, reply); break;
            }
            WakeTicker();
            return true;
        }
    }

    void Submit(Request request, ByteSink reply)
    {
        SubmitPlan plan = request.Plan!;
        if (byId.ContainsKey(request.DagId))
        {
            Wire.Error(reply, "duplicate-dag");
            return;
        }
        if (plan.Error is not null || plan.Dag is null)
        {
            Wire.Error(reply, plan.Error ?? "cycle");
            return;
        }
        Dag dag = plan.Dag;
        dag.Seq = dags.Count + 1;
        byId.Add(dag.Id, dag);
        dags.Add(dag);
        foreach (Job job in dag.Jobs)
        {
            if (job.PendingDeps == 0)
            {
                MakeReady(job, clock);
            }
        }
        ScheduleStep(clock);
        Wire.Done(reply);
    }

    void Tick(Request request, ByteSink reply)
    {
        if (!real)
        {
            AdvanceTo(clock + request.Ms);
        }
        Wire.Time(reply, clock);
    }

    void Cancel(Request request, ByteSink reply)
    {
        if (!byId.TryGetValue(request.DagId, out Dag? dag))
        {
            Wire.Error(reply, "unknown-dag");
            return;
        }
        CancelDag(dag, clock);
        ScheduleStep(clock);
        Wire.Done(reply);
    }

    void Report(Request request, ByteSink reply)
    {
        if (!byId.TryGetValue(request.DagId, out Dag? dag))
        {
            Wire.Error(reply, "unknown-dag");
            return;
        }
        Wire.Report(reply, dag, clock);
    }

    // ---------------------------------------------------------------- stop (R7)

    /// <summary>
    /// Cancels every job that is not final, all at once and with no scheduling step, then writes one report line
    /// per DAG in the order of submission. After this no request is processed any more.
    /// </summary>
    public void Stop(Stream stdout)
    {
        lock (gate)
        {
            SyncClock();
            stopped = true;
            foreach (Dag dag in dags)
            {
                CancelDag(dag, clock);
            }
            WriteReports(stdout);
        }
    }

    void WriteReports(Stream stdout)
    {
        var line = new ByteSink();
        foreach (Dag dag in dags)
        {
            line.Clear();
            Wire.ReportObject(line, dag, clock);
            line.Append("\n"u8);
            stdout.Write(line.Span);
        }
        stdout.Flush();
    }

    // ---------------------------------------------------------------- the clock (R13, R20, R24)

    /// <summary>Real mode: brings the clock to the stopwatch reading, processing every due instant on the way.</summary>
    void SyncClock()
    {
        if (real)
        {
            AdvanceTo(watch.ElapsedMilliseconds);
        }
    }

    /// <summary>Processes, in increasing order, every instant up to and including <paramref name="target"/> at which something is due.</summary>
    void AdvanceTo(long target)
    {
        while (true)
        {
            long due = NextDue();
            if (due < 0 || due > target)
            {
                break;
            }
            ProcessInstant(due);
        }
        clock = Math.Max(clock, target);
    }

    /// <summary>The four steps of R24 for one instant. Step 3 happens inside steps 1 and 2 (see EndAttempt) at the same instant.</summary>
    void ProcessInstant(long t)
    {
        clock = t;
        EndAttemptsDueBy(t);
        EndBackoffsDueBy(t);
        ScheduleStep(t);
    }

    void EndAttemptsDueBy(long t)
    {
        while (attemptEnds.TryPeek(out _, out long time) && time <= t)
        {
            Due due = attemptEnds.Dequeue();
            if (IsLive(due, JobState.Running))
            {
                EndAttempt(due.Job, t);
            }
        }
    }

    /// <summary>Includes a backoff of 0 that began in step 1 of this same instant.</summary>
    void EndBackoffsDueBy(long t)
    {
        while (backoffEnds.TryPeek(out _, out long time) && time <= t)
        {
            Due due = backoffEnds.Dequeue();
            if (IsLive(due, JobState.Backoff))
            {
                MakeReady(due.Job, t);
            }
        }
    }

    static bool IsLive(Due due, JobState expected) =>
        due.Job.State == expected && due.Job.AttemptCount == due.AttemptNo;

    /// <summary>The earliest instant at which a live event is due, or -1; stale events at the head are dropped.</summary>
    long NextDue()
    {
        long ends = EarliestLive(attemptEnds, JobState.Running);
        long backs = EarliestLive(backoffEnds, JobState.Backoff);
        if (ends < 0)
        {
            return backs;
        }
        return backs < 0 ? ends : Math.Min(ends, backs);
    }

    static long EarliestLive(PriorityQueue<Due, long> queue, JobState expected)
    {
        while (queue.TryPeek(out Due due, out long time))
        {
            if (IsLive(due, expected))
            {
                return time;
            }
            queue.Dequeue();
        }
        return -1;
    }

    // ---------------------------------------------------------------- real-mode loop support

    /// <summary>Brings the clock up to date and returns the ms to wait for the next due instant, or -1 for none.</summary>
    public long CatchUpAndDelayToNext()
    {
        lock (gate)
        {
            if (stopped)
            {
                return -1;
            }
            SyncClock();
            long due = NextDue();
            return due < 0 ? -1 : Math.Max(1, due - watch.ElapsedMilliseconds);
        }
    }

    public Task<bool> WaitForWakeAsync(TimeSpan timeout, CancellationToken token) => wake.WaitAsync(timeout, token);

    void WakeTicker()
    {
        if (real && wake.CurrentCount == 0)
        {
            wake.Release();
        }
    }

    // ---------------------------------------------------------------- attempts (R17, R18)

    void EndAttempt(Job job, long t)
    {
        int n = job.AttemptCount;
        AttemptResult result = ResultOfAttempt(job, n);
        ref Attempt attempt = ref job.Current;
        attempt.End = t;
        attempt.Result = result;
        running--;
        if (result == AttemptResult.Ok)
        {
            Succeed(job, t);
        }
        else if (n <= job.Retries)
        {
            EnterBackoff(job, n, t);
        }
        else
        {
            Fail(job);
        }
    }

    static AttemptResult ResultOfAttempt(Job job, int n)
    {
        if (job.TimesOut)
        {
            return AttemptResult.Timeout;
        }
        return job.OutcomeIsOk(n) ? AttemptResult.Ok : AttemptResult.Fail;
    }

    void EnterBackoff(Job job, int n, long end)
    {
        job.State = JobState.Backoff;
        long until = end + BackoffDelay(job.Dag, n);
        backoffEnds.Enqueue(new Due(job, n), until);
    }

    /// <summary>R18: min(base * 2^(n-1), cap), computed by doubling so that it cannot overflow.</summary>
    static long BackoffDelay(Dag dag, int n)
    {
        long delay = dag.BackoffBase;
        for (int i = 1; i < n && delay < dag.BackoffCap; i++)
        {
            delay *= 2;
        }
        return Math.Min(delay, dag.BackoffCap);
    }

    // ---------------------------------------------------------------- states (R19)

    void MakeReady(Job job, long t)
    {
        job.State = JobState.Ready;
        job.ReadyAt = t;
        readyQueue.Enqueue(job, job);
    }

    void SetFinal(Job job, JobState state)
    {
        job.State = state;
        Dag dag = job.Dag;
        dag.FinalCount++;
        if (dag.IsDone)
        {
            dag.ReleaseGraph();
        }
    }

    /// <summary>Step 3 for a success: every pending dependent whose last dependency this was becomes ready at t.</summary>
    void Succeed(Job job, long t)
    {
        Dag dag = job.Dag;
        foreach (int pos in dag.DependentsOf(job.Pos))
        {
            Job next = dag.Jobs[pos];
            if (next.State == JobState.Pending && --next.PendingDeps == 0)
            {
                MakeReady(next, t);
            }
        }
        SetFinal(job, JobState.Succeeded);
    }

    /// <summary>Step 3 for a final failure: every pending job below it, through the whole DAG, becomes skipped.</summary>
    void Fail(Job job)
    {
        SkipBelow(job);
        SetFinal(job, JobState.Failed);
    }

    void SkipBelow(Job origin)
    {
        skipStack.Push(origin);
        while (skipStack.Count > 0)
        {
            Job current = skipStack.Pop();
            Dag dag = current.Dag;
            foreach (int pos in dag.DependentsOf(current.Pos))
            {
                Job next = dag.Jobs[pos];
                if (next.State == JobState.Pending)
                {
                    SetFinal(next, JobState.Skipped);
                    skipStack.Push(next);
                }
            }
        }
    }

    // ---------------------------------------------------------------- scheduling (R23)

    /// <summary>Starts the first job of the ready queue while a slot is free and the queue is not empty.</summary>
    void ScheduleStep(long t)
    {
        while (running < slots && readyQueue.TryDequeue(out Job? job, out _))
        {
            if (job.State == JobState.Ready)
            {
                StartAttempt(job, t);
            }
        }
    }

    void StartAttempt(Job job, long t)
    {
        job.BeginAttempt(t);
        job.State = JobState.Running;
        running++;
        attemptEnds.Enqueue(new Due(job, job.AttemptCount), t + job.RunLength);
    }

    // ---------------------------------------------------------------- cancellation (R14)

    void CancelDag(Dag dag, long t)
    {
        if (dag.IsDone)
        {
            return;
        }
        foreach (Job job in dag.Jobs)
        {
            if (!job.IsFinal)
            {
                CancelJob(job, t);
            }
        }
    }

    void CancelJob(Job job, long t)
    {
        if (job.State == JobState.Running)
        {
            ref Attempt attempt = ref job.Current;
            attempt.End = t;
            attempt.Result = AttemptResult.Cancelled;
            running--;
        }
        SetFinal(job, JobState.Cancelled);
    }
}
