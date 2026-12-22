// The data of the scheduler: states, results, jobs and DAGs.

// The eight job states (R19). The numbers index STATE_NAMES.
export const PENDING = 0;
export const READY = 1;
export const RUNNING = 2;
export const BACKOFF = 3;
export const SUCCEEDED = 4;
export const FAILED = 5;
export const SKIPPED = 6;
export const CANCELLED = 7;

export const STATE_NAMES: readonly string[] = [
  'pending',
  'ready',
  'running',
  'backoff',
  'succeeded',
  'failed',
  'skipped',
  'cancelled',
];

// Attempt results (R26). The numbers index RESULT_NAMES.
export const RESULT_OK = 0;
export const RESULT_FAIL = 1;
export const RESULT_TIMEOUT = 2;
export const RESULT_CANCELLED = 3;

export const RESULT_NAMES: readonly string[] = ['ok', 'fail', 'timeout', 'cancelled'];

export function isFinalState(state: number): boolean {
  return state >= SUCCEEDED;
}

// A job as the client submitted it (R16), already checked for form.
export interface JobSpec {
  id: string;
  deps: string[];
  duration: number;
  timeout: number;
  retries: number;
  results: number[]; // RESULT_OK or RESULT_FAIL per element
}

export interface Submission {
  dag: string;
  base: number;
  cap: number;
  jobs: JobSpec[];
}

// Shared by every job that has not run yet; a job takes its own array at its first attempt.
export const NO_ATTEMPTS: number[] = [];

// The outcome of attempt n is results[n-1], or the last element past the end (R16).
// Only the first 11 attempts can happen (R31: retries at most 10), so 11 bits hold them all.
const MAX_ATTEMPTS = 11;

function failBitsOf(results: number[]): number {
  let bits = 0;
  for (let n = 1; n <= MAX_ATTEMPTS; n++) {
    if (results[Math.min(n, results.length) - 1] === RESULT_FAIL) bits |= 1 << (n - 1);
  }
  return bits;
}

export class Job {
  readonly id: string;
  readonly dag: Dag;
  readonly pos: number;
  readonly duration: number;
  readonly timeout: number;
  readonly retries: number;
  // Outcomes of attempts 1..11 as bits (bit n-1 set = fail); a job has at most 11 attempts (R <= 10).
  readonly failBits: number;
  state: number;
  remaining: number; // dependencies that have not succeeded yet
  readyAt = 0;
  // Attempts as flat triples: start, end (-1 while running), result (-1 while running).
  attempts: number[] = NO_ATTEMPTS;

  constructor(dag: Dag, pos: number, spec: JobSpec, remaining: number) {
    this.id = spec.id;
    this.dag = dag;
    this.pos = pos;
    this.duration = spec.duration;
    this.timeout = spec.timeout;
    this.retries = spec.retries;
    this.failBits = failBitsOf(spec.results);
    this.remaining = remaining;
    this.state = remaining === 0 ? READY : PENDING;
  }

  // R16: the outcome of the n-th attempt, RESULT_OK or RESULT_FAIL.
  outcomeOf(n: number): number {
    return (this.failBits >> (Math.min(n, MAX_ATTEMPTS) - 1)) & 1 ? RESULT_FAIL : RESULT_OK;
  }

  get attemptCount(): number {
    return this.attempts.length / 3;
  }
}

export class Dag {
  readonly seq: number;
  readonly id: string;
  readonly base: number;
  readonly cap: number;
  jobs: Job[] = [];
  finalCount = 0;
  // Dependents in compressed form: the dependents of job p are
  // dependentTo[dependentStart[p] .. dependentStart[p + 1]). Freed when the DAG is done.
  dependentStart: Int32Array | null = null;
  dependentTo: Uint16Array | null = null;

  constructor(seq: number, id: string, base: number, cap: number) {
    this.seq = seq;
    this.id = id;
    this.base = base;
    this.cap = cap;
  }

  get isDone(): boolean {
    return this.finalCount === this.jobs.length;
  }
}
