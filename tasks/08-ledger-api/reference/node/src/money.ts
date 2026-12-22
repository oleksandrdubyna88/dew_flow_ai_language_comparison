// Money values (R2, R3, R6): whole hundredths held as bigint, written in one grammar only.

const MONEY_GRAMMAR = /^(?:0|[1-9][0-9]{0,14})\.[0-9]{2}$/;

// Returns the hundredths of a money value, or null when `value` is not a string of the R2 grammar.
export function parseMoney(value: unknown): bigint | null {
  if (typeof value !== 'string' || !MONEY_GRAMMAR.test(value)) {
    return null;
  }
  return BigInt(value.replace('.', ''));
}

// Writes hundredths in the R2 grammar: the whole part, a full stop, two digits.
export function formatMoney(hundredths: bigint): string {
  const digits = hundredths.toString().padStart(3, '0');
  return `${digits.slice(0, -2)}.${digits.slice(-2)}`;
}

// R6: amount * 5 / 1000, rounded to the nearest hundredth, a tie going up. Integers only.
export function feeOf(amount: bigint): bigint {
  return (amount * 5n + 500n) / 1000n;
}
