// Evaluation of a rule (3.3): the steps in order, each failure by the order of R21/R22.
// Evaluation is synchronous, so one whole rule runs with no other request in between (R29).

import type { Json } from './json.ts';
import { membersOf, OperationFailed, propertyEntries, REGISTRY } from './registry.ts';
import type { Member, Obj, Op, Prop } from './registry.ts';
import { convert, valueText } from './values.ts';
import type { Value } from './values.ts';

export type ErrorCode =
  | 'unknown-object' | 'unknown-member' | 'not-a-property' | 'not-callable'
  | 'read-only' | 'arity' | 'argument' | 'operation';

const STATUS: Readonly<Record<ErrorCode, number>> = {
  'unknown-object': 404,
  'unknown-member': 404,
  'not-a-property': 400,
  'not-callable': 400,
  'read-only': 400,
  'arity': 400,
  'argument': 400,
  'operation': 422,
};

export class StepFailure extends Error {
  readonly code: ErrorCode;

  constructor(code: ErrorCode) {
    super(code);
    this.code = code;
  }

  get status(): number {
    return STATUS[this.code];
  }
}

export type RuleOutcome =
  | { readonly ok: true; readonly values: Value[] }
  | { readonly ok: false; readonly failure: StepFailure; readonly step: number };

function stringField(step: Map<string, Json>, key: string): string | undefined {
  const j = step.get(key);
  return j !== undefined && j.t === 'str' ? j.v : undefined;
}

function lookupObject(step: Map<string, Json>): Obj {
  const name = stringField(step, 'object');
  const obj = name === undefined ? undefined : REGISTRY.get(name);
  if (obj === undefined) throw new StepFailure('unknown-object');
  return obj;
}

function lookupMember(obj: Obj, name: string | undefined): Member {
  const member = name === undefined ? undefined : membersOf(obj.type).get(name);
  if (member === undefined) throw new StepFailure('unknown-member');
  return member;
}

function requireProperty(member: Member): Prop {
  if (member.kind !== 'prop') throw new StepFailure('not-a-property');
  return member;
}

function requireOperation(member: Member): Op {
  if (member.kind !== 'op') throw new StepFailure('not-callable');
  return member;
}

function currentValue(obj: Obj, name: string): Value {
  return obj.props.get(name) ?? null;
}

function readStep(obj: Obj, name: string, member: Member): Value {
  requireProperty(member);
  return currentValue(obj, name);
}

function setStep(step: Map<string, Json>, obj: Obj, name: string, member: Member): Value {
  const prop = requireProperty(member);
  if (prop.readOnly) throw new StepFailure('read-only');
  const raw = step.get('value');
  if (raw === undefined) throw new StepFailure('argument');
  const converted = convert(prop.type, raw);
  if (!converted.ok) throw new StepFailure('argument');
  obj.props.set(name, converted.value);
  return currentValue(obj, name);
}

function argumentList(step: Map<string, Json>): Json[] | null {
  const args = step.get('args');
  if (args === undefined) return [];
  return args.t === 'arr' ? args.v : null;
}

function convertArguments(op: Op, list: readonly Json[]): Value[] {
  const values: Value[] = [];
  for (const [i, param] of op.params.entries()) {
    const j = list[i];
    const converted = j === undefined ? { ok: false as const } : convert(param, j);
    if (!converted.ok) throw new StepFailure('argument');
    values.push(converted.value);
  }
  return values;
}

function callStep(step: Map<string, Json>, obj: Obj, member: Member): Value {
  const op = requireOperation(member);
  const list = argumentList(step);
  if (list === null) throw new StepFailure('argument'); // `args` is present and is not an array
  if (list.length !== op.params.length) throw new StepFailure('arity');
  const args = convertArguments(op, list);
  try {
    return op.run(obj, args);
  } catch (e) {
    if (e instanceof OperationFailed) throw new StepFailure('operation');
    throw e;
  }
}

// Applies one step against the current state and returns its result.
function applyStep(stepJson: Json): Value {
  if (stepJson.t !== 'obj') throw new StepFailure('unknown-object');
  const step = stepJson.v;
  const obj = lookupObject(step);
  const getName = stringField(step, 'get');
  if (getName !== undefined) return readStep(obj, getName, lookupMember(obj, getName));
  const setName = stringField(step, 'set');
  if (setName !== undefined) return setStep(step, obj, setName, lookupMember(obj, setName));
  return callStep(step, obj, lookupMember(obj, stringField(step, 'call')));
}

export function evaluateRule(steps: readonly Json[]): RuleOutcome {
  const values: Value[] = [];
  for (const [index, stepJson] of steps.entries()) {
    try {
      values.push(applyStep(stepJson));
    } catch (e) {
      if (e instanceof StepFailure) return { ok: false, failure: e, step: index };
      throw e;
    }
  }
  return { ok: true, values };
}

// ---- reply bodies (R15, R19, R20, R23) ----

// What the service keeps of a rule's results for GET /rules/<token> (R24): the written body
// text of the entries, in pieces. A string result is not written into the text: it is kept as
// the same string object the registry holds (one label read in 50 steps is stored once) and
// written when the body is. Writing the body from the pieces gives the same bytes every time.
export interface KeptString {
  readonly str: string;
}
export type KeptResults = readonly (string | KeptString)[];

function entryText(value: string): string {
  return `{"value":${value}}`;
}

export function keepResults(values: readonly Value[]): KeptResults {
  const kept: (string | KeptString)[] = [];
  let text: string[] = []; // flat text between two string results
  for (const [i, v] of values.entries()) {
    if (i > 0) text.push(',');
    if (typeof v !== 'string') {
      text.push(entryText(valueText(v)));
      continue;
    }
    kept.push(text.join(''), { str: v });
    text = [];
  }
  kept.push(text.join(''));
  return kept;
}

export function resultsBody(token: string, kept: KeptResults): string {
  const entries = kept.map((k) => (typeof k === 'string' ? k : entryText(JSON.stringify(k.str)))).join('');
  return `{"rule":${JSON.stringify(token)},"results":[${entries}]}`;
}

export function errorBody(code: string, step: number | null): string {
  return `{"error":${JSON.stringify(code)},"step":${step === null ? 'null' : step}}`;
}

export function objectBody(obj: Obj): string {
  const props = propertyEntries(obj)
    .map(([key, v]) => `${JSON.stringify(key)}:${valueText(v)}`)
    .join(',');
  return `{"name":${JSON.stringify(obj.name)},"type":${JSON.stringify(obj.type)},"properties":{${props}}}`;
}
