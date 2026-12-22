// How a stored value is held. A short value is a Latin-1 string: one byte per character, so any
// bytes map to one string and back without loss, and it costs little memory per entry. A long value
// is a Buffer of its own, copied out of the read buffer, so that a GET reply can write it as it is,
// with no second copy. A value is never changed in place, so a queued write may share it.

export type Value = string | Buffer;

/** Values up to this many bytes are held as strings. */
export const SHORT_VALUE = 4096;

/** Hold the bytes of a request element as a value. The bytes are copied. */
export function toValue(bytes: Buffer): Value {
  if (bytes.length <= SHORT_VALUE) return bytes.toString('latin1');
  const copy = Buffer.allocUnsafeSlow(bytes.length);
  bytes.copy(copy);
  return copy;
}

/** The text of a value, or undefined when it is longer than `maxLength` bytes. */
export function shortText(value: Value, maxLength: number): string | undefined {
  if (value.length > maxLength) return undefined;
  return typeof value === 'string' ? value : value.toString('latin1');
}
