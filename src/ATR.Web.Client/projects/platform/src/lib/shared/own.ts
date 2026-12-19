/**
 * The value `record` holds under `key` as its own property, and undefined for every other key. A key that comes from
 * outside the client (a token of an answer, a segment of the address) is looked up with this: indexing the record
 * would answer `constructor`, `toString` and `__proto__` with what every object inherits.
 */
export function ownValue<T>(record: Readonly<Record<string, T>>, key: string): T | undefined {
  return Object.hasOwn(record, key) ? record[key] : undefined;
}
