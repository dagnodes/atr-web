import { HttpErrorResponse } from '@angular/common/http';
import { Observable, catchError, map, throwError } from 'rxjs';
import { ResponseError, ResponseStatus } from '../../api/models';
import { StrictHttpResponse } from '../../api/strict-http-response';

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
  ) {
    const serviceMessage = textOf(responseStatus?.message);
    super(serviceMessage ?? `The request failed with status ${status}.`);
    this.name = 'ApiError';
    this.serviceMessage = serviceMessage;
  }

  /** The message the server gave for one request field, such as `cursor`. */
  fieldError(fieldName: string): string | undefined {
    return textOf(this.errorsNaming(fieldName)[0]?.message);
  }

  /** True when the server's errors name the request field, whatever message it gave for it. */
  namesField(fieldName: string): boolean {
    return this.errorsNaming(fieldName).length > 0;
  }

  private errorsNaming(fieldName: string): ResponseError[] {
    const errors: unknown = this.responseStatus?.errors;
    return Array.isArray(errors)
      ? errors.filter(
          (error: unknown): error is ResponseError =>
            typeof error === 'object' &&
            error !== null &&
            (error as ResponseError).fieldName === fieldName,
        )
      : [];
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
