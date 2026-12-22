// Checks of a submission (R12) and the dependency graph built from it.
import type { Submission } from './model.ts';

export type SubmitError = 'duplicate-job' | 'unknown-dependency' | 'cycle';

export interface Graph {
  remaining: Int32Array; // unique dependencies of each job
  dependentStart: Int32Array;
  dependentTo: Uint16Array;
}

// Returns the position of every job id, or null when two jobs carry the same id.
function indexJobs(sub: Submission): Map<string, number> | null {
  const index = new Map<string, number>();
  for (let i = 0; i < sub.jobs.length; i++) {
    if (index.has(sub.jobs[i].id)) return null;
    index.set(sub.jobs[i].id, i);
  }
  return index;
}

// The unique (dependency, dependent) pairs as two parallel arrays, or null when
// a dependency names no job of the submission. A repeated dependency counts once.
function collectEdges(sub: Submission, index: Map<string, number>): { from: number[]; to: number[] } | null {
  const from: number[] = [];
  const to: number[] = [];
  const lastSeenBy = new Int32Array(sub.jobs.length).fill(-1);
  for (let i = 0; i < sub.jobs.length; i++) {
    for (const name of sub.jobs[i].deps) {
      const dep = index.get(name);
      if (dep === undefined) return null;
      if (lastSeenBy[dep] === i) continue;
      lastSeenBy[dep] = i;
      from.push(dep);
      to.push(i);
    }
  }
  return { from, to };
}

function buildGraph(n: number, from: number[], to: number[]): Graph {
  const remaining = new Int32Array(n);
  const dependentStart = new Int32Array(n + 1);
  for (let e = 0; e < from.length; e++) {
    remaining[to[e]]++;
    dependentStart[from[e] + 1]++;
  }
  for (let i = 0; i < n; i++) dependentStart[i + 1] += dependentStart[i];
  const fill = dependentStart.slice(0, n);
  const dependentTo = new Uint16Array(from.length); // a position in the DAG: at most 999
  for (let e = 0; e < from.length; e++) dependentTo[fill[from[e]]++] = to[e];
  return { remaining, dependentStart, dependentTo };
}

// Kahn's method: true when every job can be reached from the jobs without dependencies.
function isAcyclic(graph: Graph): boolean {
  const n = graph.remaining.length;
  const left = graph.remaining.slice();
  const stack: number[] = [];
  for (let i = 0; i < n; i++) if (left[i] === 0) stack.push(i);
  let visited = 0;
  for (let job = stack.pop(); job !== undefined; job = stack.pop()) {
    visited++;
    for (let e = graph.dependentStart[job]; e < graph.dependentStart[job + 1]; e++) {
      if (--left[graph.dependentTo[e]] === 0) stack.push(graph.dependentTo[e]);
    }
  }
  return visited === n;
}

// Checks in the order of R12 (after the duplicate-dag check, which needs the
// scheduler's DAG table) and returns the graph or the first error.
export function checkSubmission(sub: Submission): Graph | SubmitError {
  const index = indexJobs(sub);
  if (index === null) return 'duplicate-job';
  const edges = collectEdges(sub, index);
  if (edges === null) return 'unknown-dependency';
  const graph = buildGraph(sub.jobs.length, edges.from, edges.to);
  return isAcyclic(graph) ? graph : 'cycle';
}
