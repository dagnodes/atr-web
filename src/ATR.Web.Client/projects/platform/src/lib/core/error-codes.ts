/**
 * The error codes this client answers in a way of its own. The contract types a code as a string, so a comparison with
 * a misspelled literal compiles; a misspelled name of this object does not.
 */
export const ERROR_CODES = {
  quotaExceeded: 'QuotaExceeded',
  serviceBusy: 'ServiceBusy',
  wrongSessionHost: 'WrongSessionHost',
} as const;

/** The keys this client reads from the `meta` of an error. */
export const ERROR_META_KEYS = {
  sessionHost: 'sessionHost',
  traceId: 'traceId',
} as const;
