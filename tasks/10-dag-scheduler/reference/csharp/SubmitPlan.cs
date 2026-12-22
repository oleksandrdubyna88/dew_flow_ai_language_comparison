namespace App;

/// <summary>
/// The checks of R12 that need no scheduler state (duplicate job, unknown dependency, cycle), done before the
/// lock is taken. The result is either an error code or a fully built DAG that is not yet accepted.
/// </summary>
sealed class SubmitPlan
{
    public string? Error { get; }
    public Dag? Dag { get; }

    SubmitPlan(string? error, Dag? dag)
    {
        Error = error;
        Dag = dag;
    }

    static SubmitPlan Fail(string code) => new(code, null);

    public static SubmitPlan Build(Request request)
    {
        List<JobSpec> specs = request.Jobs;
        Dictionary<string, int> index = IndexById(specs);
        if (index.Count != specs.Count)
        {
            return Fail("duplicate-job");
        }
        int[][]? deps = ResolveAll(specs, index);
        if (deps is null)
        {
            return Fail("unknown-dependency");
        }
        var dag = new Dag(request.DagId, request.BackoffBase, request.BackoffCap);
        dag.Jobs = CreateJobs(dag, specs, deps);
        BuildGraph(dag, deps);
        return IsAcyclic(dag) ? new SubmitPlan(null, dag) : Fail("cycle");
    }

    static Dictionary<string, int> IndexById(List<JobSpec> specs)
    {
        var index = new Dictionary<string, int>(specs.Count, StringComparer.Ordinal);
        for (int i = 0; i < specs.Count; i++)
        {
            index.TryAdd(specs[i].Id, i);
        }
        return index;
    }

    /// <summary>The dependencies of every job as sorted, distinct positions; null when one names no job of the submission.</summary>
    static int[][]? ResolveAll(List<JobSpec> specs, Dictionary<string, int> index)
    {
        var all = new int[specs.Count][];
        for (int i = 0; i < specs.Count; i++)
        {
            int[]? one = ResolveOne(specs[i].Deps, index);
            if (one is null)
            {
                return null;
            }
            all[i] = one;
        }
        return all;
    }

    static int[]? ResolveOne(string[] names, Dictionary<string, int> index)
    {
        if (names.Length == 0)
        {
            return Array.Empty<int>();
        }
        var positions = new int[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            if (!index.TryGetValue(names[i], out positions[i]))
            {
                return null;
            }
        }
        Array.Sort(positions);
        return Distinct(positions);
    }

    static int[] Distinct(int[] sorted)
    {
        int count = 1;
        for (int i = 1; i < sorted.Length; i++)
        {
            if (sorted[i] != sorted[count - 1])
            {
                sorted[count++] = sorted[i];
            }
        }
        return count == sorted.Length ? sorted : sorted[..count];
    }

    static Job[] CreateJobs(Dag dag, List<JobSpec> specs, int[][] deps)
    {
        var jobs = new Job[specs.Count];
        for (int i = 0; i < jobs.Length; i++)
        {
            jobs[i] = new Job(specs[i].Id, dag, i, specs[i]) { PendingDeps = deps[i].Length };
        }
        return jobs;
    }

    /// <summary>Stores, for every job, the list of jobs that depend on it (compressed rows: starts + one flat array).</summary>
    static void BuildGraph(Dag dag, int[][] deps)
    {
        var starts = new int[deps.Length + 1];
        foreach (int[] row in deps)
        {
            foreach (int dep in row)
            {
                starts[dep + 1]++;
            }
        }
        for (int i = 0; i < deps.Length; i++)
        {
            starts[i + 1] += starts[i];
        }
        var flat = new int[starts[deps.Length]];
        var fill = new int[deps.Length];
        for (int job = 0; job < deps.Length; job++)
        {
            foreach (int dep in deps[job])
            {
                flat[starts[dep] + fill[dep]++] = job;
            }
        }
        dag.SetGraph(starts, flat);
    }

    /// <summary>Kahn's algorithm; a job that depends on itself never gets its count down to 0.</summary>
    static bool IsAcyclic(Dag dag)
    {
        Job[] jobs = dag.Jobs;
        var waiting = new int[jobs.Length];
        var queue = new Queue<int>();
        for (int i = 0; i < jobs.Length; i++)
        {
            waiting[i] = jobs[i].PendingDeps;
            if (waiting[i] == 0)
            {
                queue.Enqueue(i);
            }
        }
        int visited = 0;
        while (queue.Count > 0)
        {
            int pos = queue.Dequeue();
            visited++;
            foreach (int next in dag.DependentsOf(pos))
            {
                if (--waiting[next] == 0)
                {
                    queue.Enqueue(next);
                }
            }
        }
        return visited == jobs.Length;
    }
}
