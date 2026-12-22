// The scheduler: one clock, one set of DAGs, one ready queue, one due-instant loop.
// Everything runs on the single event-loop thread, one request at a time (R25).
import { checkSubmission } from './graph.ts';
import type { SubmitError } from './graph.ts';
import { Heap } from './heap.ts';
import {
  BACKOFF,
  CANCELLED,
  Dag,
  FAILED,
  Job,
  NO_ATTEMPTS,
  PENDING,
  READY,
  RESULT_CANCELLED,
  RESULT_OK,
  RESULT_TIMEOUT,
  RUNNING,
  SKIPPED,
  SUCCEEDED,
  isFinalState,
} from './model.ts';
import type { Submission } from './model.ts';

// Two kinds of due events. At one instant the attempt ends come first (R24 step 1).
const ATTEMPT_END = 0;
const BACKOFF_END = 1;

interface Due {
  time: number;
  kind: number;
  job: Job;
  n: number; // the attempt number the event belongs to
}

function dueLess(a: Due, b: Due): boolean {
  return a.time !== b.time ? a.time < b.time : a.kind < b.kind;
}

// The ready queue order of R23: ready instant, DAG sequence, position.
function readyLess(a: Job, b: Job): boolean {
  if (a.readyAt !== b.readyAt) return a.readyAt < b.readyAt;
  if (a.dag.seq !== b.dag.seq) return a.dag.seq < b.dag.seq;
  return a.pos < b.pos;
}

// An event is stale when its job has left the state the event was made for
// (a cancellation does not search the heap; it leaves the event to be skipped).
function isStale(ev: Due): boolean {
  const wanted = ev.kind === ATTEMPT_END ? RUNNING : BACKOFF;
  return ev.job.state !== wanted || ev.job.attemptCount !== ev.n;
}

export class Scheduler {
  now = 0;
  private running = 0;
  private readonly slots: number;
  private readonly readClock: (() => number) | null;
  private readonly dagsById = new Map<string, Dag>();
  private readonly dagsInOrder: Dag[] = [];
  private readonly due = new Heap<Due>(dueLess);
  private readonly queue = new Heap<Job>(readyLess);

  // readClock is null in virtual mode; in real mode it gives the milliseconds since readiness.
  constructor(slots: number, readClock: (() => number) | null) {
    this.slots = slots;
    this.readClock = readClock;
  }

  // ---- requests ----

  submit(sub: Submission): SubmitError | 'duplicate-dag' | null {
    this.sync();
    if (this.dagsById.has(sub.dag)) return 'duplicate-dag';
    const checked = checkSubmission(sub);
    if (typeof checked === 'string') return checked;
    const dag = new Dag(this.dagsInOrder.length + 1, sub.dag, sub.base, sub.cap);
    dag.dependentStart = checked.dependentStart;
    dag.dependentTo = checked.dependentTo;
    dag.jobs = sub.jobs.map((spec, pos) => new Job(dag, pos, spec, checked.remaining[pos]));
    this.dagsById.set(dag.id, dag);
    this.dagsInOrder.push(dag);
    for (const job of dag.jobs) this.enqueueIfReady(job, this.now);
    this.schedule(this.now);
    return null;
  }

  tick(ms: number): void {
    this.advanceTo(this.now + ms);
  }

  cancel(id: string): boolean {
    this.sync();
    const dag = this.dagsById.get(id);
    if (dag === undefined) return false;
    this.cancelDag(dag, this.now);
    this.schedule(this.now);
    return true;
  }

  find(id: string): Dag | undefined {
    this.sync();
    return this.dagsById.get(id);
  }

  // The stop (R7): cancel everything at once, with no scheduling step.
  // Returns the DAGs in the order of submission.
  stop(): Dag[] {
    this.sync();
    for (const dag of this.dagsInOrder) this.cancelDag(dag, this.now);
    return this.dagsInOrder;
  }

  // ---- the clock ----

  // In real mode: bring the state up to the monotonic clock. In virtual mode: nothing happens.
  sync(): void {
    if (this.readClock === null) return;
    this.advanceTo(Math.max(this.readClock(), this.now));
  }

  // The instant of the next live event, or null. Used to arm the one timer of real mode.
  nextDue(): number | null {
    for (let top = this.due.peek(); top !== undefined; top = this.due.peek()) {
      if (!isStale(top)) return top.time;
      this.due.pop();
    }
    return null;
  }

  // R13: process every due instant up to target in increasing order, then set the clock.
  private advanceTo(target: number): void {
    for (let top = this.due.peek(); top !== undefined && top.time <= target; top = this.due.peek()) {
      this.now = top.time;
      this.processInstant(top.time);
    }
    this.now = target;
  }

  // R24: the four steps of one instant.
  private processInstant(t: number): void {
    this.endAttemptsAt(t);
    this.endBackoffsAt(t);
    // Step 3 (pending jobs becoming ready or skipped) happens inside settle(),
    // at the moment a job reaches a final state, at this same instant.
    this.schedule(t);
  }

  private endAttemptsAt(t: number): void {
    for (let top = this.due.peek(); top !== undefined && top.time === t && top.kind === ATTEMPT_END; top = this.due.peek()) {
      this.due.pop();
      if (!isStale(top)) this.endAttempt(top.job, top.n, t);
    }
  }

  private endBackoffsAt(t: number): void {
    for (let top = this.due.peek(); top !== undefined && top.time === t && top.kind === BACKOFF_END; top = this.due.peek()) {
      this.due.pop();
      if (!isStale(top)) this.makeReady(top.job, t);
    }
  }

  // ---- attempts ----

  private schedule(t: number): void {
    while (this.running < this.slots) {
      const job = this.queue.pop();
      if (job === undefined) return;
      if (job.state === READY) this.startAttempt(job, t);
    }
  }

  private startAttempt(job: Job, t: number): void {
    job.state = RUNNING;
    if (job.attempts === NO_ATTEMPTS) job.attempts = [];
    job.attempts.push(t, -1, -1);
    this.running++;
    const cutByTimeout = job.timeout > 0 && job.timeout < job.duration;
    const length = cutByTimeout ? job.timeout : job.duration;
    this.due.push({ time: t + length, kind: ATTEMPT_END, job, n: job.attemptCount });
  }

  // R17, R18: the n-th attempt of the job ends at e.
  private endAttempt(job: Job, n: number, e: number): void {
    const cutByTimeout = job.timeout > 0 && job.timeout < job.duration;
    const result = cutByTimeout ? RESULT_TIMEOUT : job.outcomeOf(n);
    this.closeAttempt(job, e, result);
    this.running--;
    if (result === RESULT_OK) this.finish(job, SUCCEEDED, e);
    else if (n <= job.retries) this.enterBackoff(job, n, e);
    else this.finish(job, FAILED, e);
  }

  private closeAttempt(job: Job, e: number, result: number): void {
    const last = job.attempts.length - 3;
    job.attempts[last + 1] = e;
    job.attempts[last + 2] = result;
  }

  private enterBackoff(job: Job, n: number, e: number): void {
    const wait = Math.min(job.dag.base * 2 ** (n - 1), job.dag.cap);
    job.state = BACKOFF;
    this.due.push({ time: e + wait, kind: BACKOFF_END, job, n });
  }

  // ---- states ----

  private enqueueIfReady(job: Job, t: number): void {
    if (job.state === READY) this.makeReady(job, t);
  }

  private makeReady(job: Job, t: number): void {
    job.state = READY;
    job.readyAt = t;
    this.queue.push(job);
  }

  // The job reaches a final state at t; its dependents follow at the same instant (R19).
  private finish(job: Job, state: number, t: number): void {
    this.markFinal(job, state);
    this.settle(job, t);
    this.releaseIfDone(job.dag);
  }

  private markFinal(job: Job, state: number): void {
    job.state = state;
    job.dag.finalCount++;
  }

  // A success may make pending dependents ready; a failure or skip skips them, through the whole DAG.
  private settle(first: Job, t: number): void {
    const dag = first.dag;
    const start = dag.dependentStart;
    const to = dag.dependentTo;
    if (start === null || to === null) return;
    const stack: Job[] = [first];
    for (let job = stack.pop(); job !== undefined; job = stack.pop()) {
      for (let e = start[job.pos]; e < start[job.pos + 1]; e++) {
        const dependent = dag.jobs[to[e]];
        if (dependent.state !== PENDING) continue;
        if (job.state === SUCCEEDED) {
          if (--dependent.remaining === 0) this.makeReady(dependent, t);
        } else {
          this.markFinal(dependent, SKIPPED);
          stack.push(dependent);
        }
      }
    }
  }

  // R14: every job of the DAG that is not final becomes cancelled at t.
  private cancelDag(dag: Dag, t: number): void {
    if (dag.isDone) return;
    for (const job of dag.jobs) {
      if (isFinalState(job.state)) continue;
      if (job.state === RUNNING) {
        this.closeAttempt(job, t, RESULT_CANCELLED);
        this.running--;
      }
      this.markFinal(job, CANCELLED);
    }
    this.releaseIfDone(dag);
  }

  // A finished DAG needs no dependency table any more.
  private releaseIfDone(dag: Dag): void {
    if (!dag.isDone) return;
    dag.dependentStart = null;
    dag.dependentTo = null;
  }
}
