import { HttpErrorResponse } from '@angular/common/http';
import { Observable, catchError, map, throwError } from 'rxjs';
import { ResponseStatus } from '../../api/models';
import { StrictHttpResponse } from '../../api/strict-http-response';

/** A failed API call: the HTTP status (0 when no response arrived) and the envelope's responseStatus, if any. */
export class ApiError extends Error {
  constructor(
    readonly status: number,
    readonly responseStatus?: ResponseStatus,
  ) {
    super(responseStatus?.message ?? `The request failed with status ${status}.`);
    this.name = 'ApiError';
  }

  /** The message the server gave for one request field, such as `cursor`. */
  fieldError(fieldName: string): string | undefined {
    return this.responseStatus?.errors?.find((error) => error.fieldName === fieldName)?.message;
  }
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

/** The shape every `{Verb}{Noun}ResponseDTO` shares. */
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
          const body: unknown = error.error;
          const status =
            typeof body === 'object' && body !== null
              ? (body as Envelope<T>).responseStatus
              : undefined;
          return throwError(
            () => new ApiError(error.status, isResponseStatus(status) ? status : undefined),
          );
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
