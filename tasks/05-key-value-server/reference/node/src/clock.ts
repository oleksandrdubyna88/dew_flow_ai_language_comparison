// Expiry instants use a monotonic clock, so a change of the wall clock never moves an expiry (R22).
// The value is in milliseconds, from an arbitrary start; only differences have a meaning.

export function now(): number {
  return performance.now();
}
