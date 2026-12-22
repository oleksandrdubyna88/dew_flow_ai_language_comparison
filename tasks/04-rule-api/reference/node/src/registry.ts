// The registry of five objects (R6) and the member tables of the three types (R4, R5).
// Members are looked up in a Map per type: a name matches only a key of that Map,
// character for character (R16), never an inherited or reflected property.

import {
  addDec, BOOLEAN, DECIMAL, dec, INTEGER, INTEGER_OR_NULL, int64InRange, isDec, roundDec, STRING, STRING_OR_NULL,
} from './values.ts';
import type { Dec, TypeSpec, Value } from './values.ts';

export type TypeName = 'registry' | 'gauge' | 'counter';

export interface Obj {
  readonly name: string;
  readonly type: TypeName;
  readonly props: Map<string, Value>;
}

export interface Prop {
  readonly kind: 'prop';
  readonly type: TypeSpec;
  readonly readOnly: boolean;
}

export interface Op {
  readonly kind: 'op';
  readonly params: readonly TypeSpec[];
  readonly run: (self: Obj, args: readonly Value[]) => Value;
}

export type Member = Prop | Op;

// An operation fails as its row in 1.2 says (code `operation`, status 422).
export class OperationFailed extends Error {}

function ro(type: TypeSpec): Prop {
  return { kind: 'prop', type, readOnly: true };
}

function rw(type: TypeSpec): Prop {
  return { kind: 'prop', type, readOnly: false };
}

function op(params: readonly TypeSpec[], run: Op['run']): Op {
  return { kind: 'op', params, run };
}

// ---- reading state with the type the tables promise ----

function readDec(self: Obj, key: string): Dec {
  const v = self.props.get(key);
  if (v === undefined || !isDec(v)) throw new Error(`state ${key} is not a decimal`);
  return v;
}

function readInt(self: Obj, key: string): bigint {
  const v = self.props.get(key);
  if (typeof v !== 'bigint') throw new Error(`state ${key} is not an integer`);
  return v;
}

function readLimit(self: Obj): bigint | null {
  const v = self.props.get('limit');
  if (v === null) return null;
  if (typeof v !== 'bigint') throw new Error('state limit is not an integer or null');
  return v;
}

// ---- operations ----

function registryFind(_self: Obj, args: readonly Value[]): Value {
  const wanted = args[0];
  for (const o of REGISTRY.values()) {
    if (o.props.get('id') === wanted) return o.name;
  }
  throw new OperationFailed('no object has that id');
}

function registryNames(): Value {
  return [...REGISTRY.keys()];
}

function gaugeCorrected(self: Obj): Value {
  return addDec(readDec(self, 'reading'), readDec(self, 'offset'));
}

function gaugeRounded(self: Obj, args: readonly Value[]): Value {
  const digits = args[0];
  if (typeof digits !== 'bigint' || digits < 0n || digits > 4n) throw new OperationFailed('digits out of range');
  return roundDec(addDec(readDec(self, 'reading'), readDec(self, 'offset')), Number(digits));
}

function gaugeShift(self: Obj, args: readonly Value[]): Value {
  const delta = args[0];
  if (self.props.get('enabled') !== true) throw new OperationFailed('gauge is not enabled');
  if (delta === undefined || !isDec(delta)) throw new Error('shift needs a decimal');
  const next = addDec(readDec(self, 'reading'), delta);
  self.props.set('reading', next);
  return next;
}

function gaugeReset(self: Obj): Value {
  self.props.set('reading', dec(0n));
  self.props.set('offset', dec(0n));
  return null;
}

function counterIncrement(self: Obj): Value {
  const next = readInt(self, 'count') + readInt(self, 'stride');
  const limit = readLimit(self);
  if (limit !== null && next > limit) throw new OperationFailed('count would pass the limit');
  if (!int64InRange(next)) throw new OperationFailed('count leaves the integer range');
  self.props.set('count', next);
  return next;
}

function counterCap(self: Obj, args: readonly Value[]): Value {
  const limit = args[0] ?? null;
  if (limit !== null && typeof limit !== 'bigint') throw new Error('cap needs an integer or null');
  self.props.set('limit', limit);
  return limit;
}

function counterReset(self: Obj): Value {
  self.props.set('count', 0n);
  return null;
}

// ---- member tables (the order of the rows is the order of `properties` in R23) ----

const REGISTRY_MEMBERS = new Map<string, Member>([
  ['id', ro(INTEGER)],
  ['size', ro(INTEGER)],
  ['find', op([INTEGER], registryFind)],
  ['names', op([], registryNames)],
]);

const GAUGE_MEMBERS = new Map<string, Member>([
  ['id', ro(INTEGER)],
  ['label', rw(STRING_OR_NULL)],
  ['unit', ro(STRING)],
  ['reading', rw(DECIMAL)],
  ['offset', rw(DECIMAL)],
  ['enabled', rw(BOOLEAN)],
  ['corrected', op([], gaugeCorrected)],
  ['rounded', op([INTEGER], gaugeRounded)],
  ['shift', op([DECIMAL], gaugeShift)],
  ['reset', op([], gaugeReset)],
]);

const COUNTER_MEMBERS = new Map<string, Member>([
  ['id', ro(INTEGER)],
  ['label', rw(STRING_OR_NULL)],
  ['count', ro(INTEGER)],
  ['stride', rw(INTEGER)],
  ['limit', rw(INTEGER_OR_NULL)],
  ['increment', op([], counterIncrement)],
  ['cap', op([INTEGER_OR_NULL], counterCap)],
  ['reset', op([], counterReset)],
]);

const MEMBERS_BY_TYPE: Readonly<Record<TypeName, Map<string, Member>>> = {
  registry: REGISTRY_MEMBERS,
  gauge: GAUGE_MEMBERS,
  counter: COUNTER_MEMBERS,
};

export function membersOf(type: TypeName): Map<string, Member> {
  return MEMBERS_BY_TYPE[type];
}

// The properties of an object in table order, for GET /objects/<name>.
export function propertyEntries(o: Obj): [string, Value][] {
  const entries: [string, Value][] = [];
  for (const [key, member] of membersOf(o.type)) {
    if (member.kind === 'prop') entries.push([key, o.props.get(key) ?? null]);
  }
  return entries;
}

// ---- the initial state (R6) ----

function make(name: string, type: TypeName, props: [string, Value][]): Obj {
  return { name, type, props: new Map(props) };
}

function initialObjects(): [string, Obj][] {
  const objects = [
    make('registry', 'registry', [['id', 1n], ['size', 5n]]),
    make('boiler', 'gauge', [
      ['id', 9007199254740993n], ['label', 'boiler room'], ['unit', 'C'],
      ['reading', dec(215000n)], ['offset', dec(-2500n)], ['enabled', true],
    ]),
    make('attic', 'gauge', [
      ['id', 72057594037927937n], ['label', null], ['unit', 'C'],
      ['reading', dec(-37500n)], ['offset', dec(5000n)], ['enabled', false],
    ]),
    make('visits', 'counter', [
      ['id', 1000000007n], ['label', 'front door'], ['count', 0n], ['stride', 1n], ['limit', null],
    ]),
    make('tickets', 'counter', [
      ['id', 9223372036854775807n], ['label', 'day pass'], ['count', 10n], ['stride', 5n], ['limit', 25n],
    ]),
  ];
  return objects.map((o) => [o.name, o]);
}

// The five objects, in the order of the table of 1.3 (this is the order of `names`).
export const REGISTRY = new Map<string, Obj>(initialObjects());
