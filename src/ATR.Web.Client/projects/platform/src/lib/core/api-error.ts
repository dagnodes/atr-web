import { HttpErrorResponse } from '@angular/common/http';
import { Observable, catchError, map, throwError } from 'rxjs';
import { ResponseError, ResponseStatus } from '../../api/models';
import { StrictHttpResponse } from '../../api/strict-http-response';
import { ERROR_CODES, ERROR_META_KEYS } from './error-codes';

/**
 * A failed API call: the HTTP status (0 when no response arrived) and the envelope's responseStatus, if any. Its
 * message is `serviceMessage`, and names the status where there is none: a page shows the message as its line, and
 * an empty line would show as no failure.
 *
 * The responseStatus is a response body typed by a cast, so what is read from it here is checked for its type. A
 * message or a list of errors of another type is read as absent, and the error keeps its status, by which a page
 * tells a 429 and a failed 2xx from the rest.
 */
export class ApiError extends Error {
  /** The service's message without the white space around it; undefined where it is no string or has no text. */
  readonly serviceMessage: string | undefined;

  constructor(
    readonly status: number,
    readonly responseStatus?: ResponseStatus,
    /** The answer's `Retry-After` where it is a count of seconds, which is the form the service sends. */
    readonly retryAfterSeconds?: number,
  ) {
    const serviceMessage = textOf(responseStatus?.message);
    super(serviceMessage ?? `The request failed with status ${status}.`);
    this.name = 'ApiError';
    this.serviceMessage = serviceMessage;
  }

  /** The message the server gave for one field of the request, by its name in the contract, such as `Cursor`. */
  fieldError(fieldName: string): string | undefined {
    return textOf(this.errorsNaming(fieldName)[0]?.message);
  }

  /** True when the server's errors name the request field, whatever message it gave for it. */
  namesField(fieldName: string): boolean {
    return this.errorsNaming(fieldName).length > 0;
  }

  /** The server's errors that name a field of the request, in its order. */
  get fieldErrors(): ResponseError[] {
    const errors: unknown = this.responseStatus?.errors;
    return Array.isArray(errors)
      ? errors.filter(
          (error: unknown): error is ResponseError =>
            typeof error === 'object' &&
            error !== null &&
            typeof (error as ResponseError).fieldName === 'string',
        )
      : [];
  }

  /** The id under which the service logged the failure. */
  get traceId(): string | undefined {
    return textOf(this.responseStatus?.meta?.[ERROR_META_KEYS.traceId]);
  }

  /** The service's stack trace, which it sends in development alone. */
  get stackTrace(): string | undefined {
    return textOf(this.responseStatus?.stackTrace);
  }

  private errorsNaming(fieldName: string): ResponseError[] {
    return this.fieldErrors.filter((error) => error.fieldName === fieldName);
  }
}

/** `value` without the white space around it where it is a string with text, and undefined otherwise. */
function textOf(value: unknown): string | undefined {
  return typeof value === 'string' && value.trim() !== '' ? value.trim() : undefined;
}

/**
 * What a page shows while the service refuses its requests with a 429. A page reads with the session, so the 429 is
 * the request quota of the session's API key; the page keeps what it shows and reads again on the next refresh.
 */
export const THROTTLED =
  "The service is limiting this API key's requests for the moment. The page reads again within a minute.";

/** True for a 429: the service refused the request without looking at what it asked for. */
export function isThrottled(error: unknown): error is ApiError {
  return error instanceof ApiError && error.status === 429;
}

/**
 * What a page shows while the service is busy. The answer says nothing of what the page asked for, so the page
 * keeps what it shows and reads again on a refresh, as under `THROTTLED`.
 */
export const SERVICE_BUSY = 'The service is busy. This page will retry automatically.';

/**
 * True for the 503 of a busy service, by its code: a 503 with another code or without one is a failure of the
 * request, such as a snapshot that cannot be read, and is the error page's.
 */
export function isServiceBusy(error: unknown): error is ApiError {
  return (
    error instanceof ApiError &&
    error.status === 503 &&
    error.responseStatus?.errorCode === ERROR_CODES.serviceBusy
  );
}

/** `isServiceBusy` for a response as an interceptor sees it, before `unwrap` makes it an `ApiError`. */
export function isServiceBusyResponse(error: HttpErrorResponse): boolean {
  const status = statusOf(error.error);
  return error.status === 503 && status?.errorCode === ERROR_CODES.serviceBusy;
}

/**
 * A read the service refused for the moment, with a 429 or as busy, which a page waits out with what it shows.
 * A page keeps one for each of its reads that is refused, until that read is answered, fails otherwise or is no
 * longer wanted: the refusals of two reads do not replace each other's wait or notice.
 */
export interface Refusal {
  /** What the page shows for it: `THROTTLED` or `SERVICE_BUSY`. */
  readonly notice: string;
  /** Its place in the order the refusals arrived, so a page with two shows the notice of the later. */
  readonly arrival: number;
  /**
   * The time of the `ELAPSED` clock from which a refresh sends the read again: the end of a busy service's
   * `Retry-After`. Undefined for a 429, whose read goes again on the next refresh.
   */
  readonly retryAt: number | undefined;
}

let arrivals = 0;

/**
 * The refusal `error` is, arrived at `elapsed`, a reading of the `ELAPSED` clock; undefined for every other
 * error, which is a failure of the request and has a line of its own.
 */
export function toRefusal(error: unknown, elapsed: number): Refusal | undefined {
  if (isServiceBusy(error)) {
    return {
      notice: SERVICE_BUSY,
      arrival: ++arrivals,
      retryAt: elapsed + (error.retryAfterSeconds ?? 0) * 1000,
    };
  }
  return isThrottled(error)
    ? { notice: THROTTLED, arrival: ++arrivals, retryAt: undefined }
    : undefined;
}

/** The notice of the refusal that arrived last among those a page still holds; undefined without one. */
export function getLatestNotice(...refusals: (Refusal | undefined)[]): string | undefined {
  let latest: Refusal | undefined;
  for (const refusal of refusals) {
    if (refusal !== undefined && (latest === undefined || refusal.arrival > latest.arrival)) {
      latest = refusal;
    }
  }
  return latest?.notice;
}

/**
 * True while one of the refusals a page still holds has a wait that has not passed at `elapsed`: a refresh then
 * sends no request, since the service is busy whichever read asks.
 */
export function hasUnexpiredWait(elapsed: number, ...refusals: (Refusal | undefined)[]): boolean {
  return refusals.some((refusal) => refusal?.retryAt !== undefined && elapsed < refusal.retryAt);
}

/**
 * What a page shows for a 2xx that is no answer (`isInvalidAnswer`): the request reached the service, and the page
 * has no result to show.
 */
export const INVALID_ANSWER = "The service's answer was incomplete or invalid.";

/**
 * True for a 2xx that is no answer: its JSON ended early or did not parse, or `unwrap` refused its envelope. The
 * interceptor leaves it to the page, which has no status to explain: a 200 is not what failed.
 */
export function isInvalidAnswer(error: unknown): boolean {
  return error instanceof ApiError && error.status >= 200 && error.status < 300;
}

/**
 * What a page says over the data it keeps showing when a read on a refresh failed, followed by the failure's own
 * line. A page the quota refused says `THROTTLED` instead.
 */
export const REFRESH_FAILED = 'The refresh failed; what is shown is from the answer before it.';

/** The shape every `{Verb}{Noun}Response` shares. */
interface Envelope<T> {
  result?: T | null;
  responseStatus?: ResponseStatus | null;
}

function isResponseStatus(value: unknown): value is ResponseStatus {
  return (
    typeof value === 'object' &&
    value !== null &&
    typeof (value as ResponseStatus).errorCode === 'string'
  );
}

/** The `responseStatus` of an error's body, where the body is an envelope that has one. */
function statusOf(body: unknown): ResponseStatus | undefined {
  const status =
    typeof body === 'object' && body !== null
      ? (body as Envelope<unknown>).responseStatus
      : undefined;
  return isResponseStatus(status) ? status : undefined;
}

/** The typed error of a failed request: its status, and the responseStatus where its body is an envelope. */
export function toApiError(error: HttpErrorResponse): ApiError {
  return new ApiError(error.status, statusOf(error.error), retryAfterSecondsOf(error));
}

/** A `Retry-After` header that is a count of seconds; a date, which the service does not send, is left out. */
function retryAfterSecondsOf(error: HttpErrorResponse): number | undefined {
  const value = error.headers.get('Retry-After');
  return value !== null && /^\d{1,9}$/.test(value) ? Number(value) : undefined;
}

/**
 * Maps a generated API call to its `result`, and every failure to an `ApiError`: an error envelope keeps its
 * responseStatus, and a response without one (a proxy page, a network failure) keeps its status alone.
 *
 * A 2xx is a failure too when it carries no `result`, or a `responseStatus` beside its `result`: an envelope holds one
 * of the two, which its schema cannot state, and taking the result would drop the error unseen.
 */
export function unwrap<T>() {
  return (source: Observable<StrictHttpResponse<Envelope<T>>>): Observable<T> =>
    source.pipe(
      catchError((error: unknown) => {
        if (error instanceof HttpErrorResponse) {
          return throwError(() => toApiError(error));
        }
        return throwError(() => error);
      }),
      map((response) => {
        const result = response.body?.result;
        const status = response.body?.responseStatus;
        if (result === undefined || result === null || (status !== undefined && status !== null)) {
          throw new ApiError(response.status, isResponseStatus(status) ? status : undefined);
        }
        return result;
      }),
    );
}
