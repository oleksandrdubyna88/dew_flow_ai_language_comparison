// The wire format: requests are read from one JSON line (R9, R11, R16);
// replies and reports are written by hand in the fixed member order (R10, R26).
import { RESULT_FAIL, RESULT_NAMES, RESULT_OK, STATE_NAMES } from './model.ts';
import type { Dag, JobSpec, Submission } from './model.ts';

export class BadRequest extends Error {}

export type Request =
  | { cmd: 'submit'; submission: Submission }
  | { cmd: 'tick'; ms: number }
  | { cmd: 'cancel'; dag: string }
  | { cmd: 'report'; dag: string };

const ID_FORM = /^[A-Za-z0-9_.-]{1,64}$/;
const MAX_COUNT = 1_000_000_000_000;

// ---- reading ----

type Fields = Record<string, unknown>;

function asObject(value: unknown): Fields {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) throw new BadRequest('object expected');
  return value as Fields;
}

function asArray(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new BadRequest('array expected');
  return value as unknown[];
}

function asId(value: unknown): string {
  if (typeof value !== 'string' || !ID_FORM.test(value)) throw new BadRequest('id expected');
  return value;
}

function asCount(value: unknown): number {
  if (typeof value !== 'number' || !Number.isSafeInteger(value) || value < 0 || value > MAX_COUNT) {
    throw new BadRequest('count expected');
  }
  return value;
}

function asResult(value: unknown): number {
  if (value === 'ok') return RESULT_OK;
  if (value === 'fail') return RESULT_FAIL;
  throw new BadRequest('result expected');
}

function readJob(value: unknown): JobSpec {
  const o = asObject(value);
  const results = asArray(o.results).map(asResult);
  if (results.length === 0) throw new BadRequest('results empty');
  const duration = asCount(o.duration);
  if (duration < 1) throw new BadRequest('duration below 1');
  return {
    id: asId(o.id),
    deps: asArray(o.deps).map(asId),
    duration,
    timeout: asCount(o.timeout),
    retries: asCount(o.retries),
    results,
  };
}

function readSubmission(o: Fields): Submission {
  const backoff = asObject(o.backoff);
  const jobs = asArray(o.jobs);
  if (jobs.length < 1 || jobs.length > 1000) throw new BadRequest('1 to 1000 jobs expected');
  return { dag: asId(o.dag), base: asCount(backoff.base), cap: asCount(backoff.cap), jobs: jobs.map(readJob) };
}

export function parseRequest(line: string): Request {
  let parsed: unknown;
  try {
    parsed = JSON.parse(line);
  } catch {
    throw new BadRequest('not JSON');
  }
  const o = asObject(parsed);
  switch (o.cmd) {
    case 'submit':
      return { cmd: 'submit', submission: readSubmission(o) };
    case 'tick': {
      const ms = asCount(o.ms);
      if (ms < 1) throw new BadRequest('ms below 1');
      return { cmd: 'tick', ms };
    }
    case 'cancel':
      return { cmd: 'cancel', dag: asId(o.dag) };
    case 'report':
      return { cmd: 'report', dag: asId(o.dag) };
    default:
      throw new BadRequest('unknown cmd');
  }
}

// ---- writing ----

export const REPLY_DONE = '{"ok":true}\n';

export function replyTime(now: number): string {
  return `{"ok":true,"now":${now}}\n`;
}

export function replyError(code: string): string {
  return `{"ok":false,"error":"${code}"}\n`;
}

export function replyReport(dag: Dag, now: number): string {
  return `{"ok":true,"report":${reportObject(dag, now)}}\n`;
}

function attemptsText(attempts: number[]): string {
  const parts: string[] = [];
  for (let i = 0; i < attempts.length; i += 3) {
    const end = attempts[i + 1];
    const tail = end < 0 ? '"end":null,"result":null' : `"end":${end},"result":"${RESULT_NAMES[attempts[i + 2]]}"`;
    parts.push(`{"n":${i / 3 + 1},"start":${attempts[i]},${tail}}`);
  }
  return parts.join(',');
}

// R26, R7: the report object of a DAG, with no wrapper and no line feed.
export function reportObject(dag: Dag, now: number): string {
  const jobs = dag.jobs.map(
    (job) => `{"id":"${job.id}","state":"${STATE_NAMES[job.state]}","attempts":[${attemptsText(job.attempts)}]}`,
  );
  return `{"dag":"${dag.id}","now":${now},"done":${dag.isDone},"jobs":[${jobs.join(',')}]}`;
}
