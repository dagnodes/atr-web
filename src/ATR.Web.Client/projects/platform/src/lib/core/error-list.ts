import { HttpErrorResponse, HttpRequest } from '@angular/common/http';
import { ErrorHandler, Injectable, inject, isDevMode, signal } from '@angular/core';
import { ApiError, toApiError } from './api-error';

/** One error the reader has not closed. */
export interface ListedError {
  readonly id: number;
  /** Where it arose: in the service's answer to a request, or in this client's own code. */
  readonly source: 'server' | 'client';
  /** The status and the code of a server error, the name of a client error. */
  readonly title: string;
  readonly message: string;
  /** The rejected fields of the request, each with its reason. */
  readonly fields: readonly { readonly name: string; readonly message: string }[];
  /** The request a server error answers, without its parameters. */
  readonly request?: string;
  /** Finds the error's line in the service log. */
  readonly traceId?: string;
  /** Present in development alone: the service sends one, and the client keeps one, in no other mode. */
  readonly stackTrace?: string;
  /** When it last occurred, in milliseconds since the epoch. */
  readonly at: number;
  /** How often it occurred while it was listed. */
  readonly count: number;
}

const NO_ANSWER = 'No complete answer arrived from the service.';
const CLIENT_FAILURE = 'A part of this page failed. Reload the page to try again.';

/**
 * The errors shown in `ErrorBoxes`, the latest first. An error stays until the reader closes it or signs out, since
 * it arrives while the reader looks elsewhere. One that occurs again while it is listed moves to the front with its
 * count, so a request that fails on every refresh has one box.
 */
@Injectable({ providedIn: 'root' })
export class ErrorList {
  private readonly listed = signal<readonly ListedError[]>([]);
  private lastId = 0;

  readonly errors = this.listed.asReadonly();

  /**
   * Lists a failed request with what the service's typed error says of it. The service decides the detail: outside
   * development its message of an unexpected failure is generic and it sends no stack trace.
   */
  addServerError(request: HttpRequest<unknown>, response: HttpErrorResponse): void {
    const error = toApiError(response);
    const code = error.responseStatus?.errorCode;
    const added = {
      source: 'server',
      title: error.status === 0 ? 'no response' : [error.status, code].filter(Boolean).join(' '),
      message: error.status === 0 ? NO_ANSWER : error.message,
      fields: error.fieldErrors.map((field) => ({
        name: field.fieldName,
        message: typeof field.message === 'string' ? field.message : '',
      })),
      request: `${request.method} ${request.url}`,
      traceId: error.traceId,
      stackTrace: error.stackTrace,
    } as const;
    const before = this.find(added);
    this.listed.update((errors) => [
      {
        ...added,
        id: before?.id ?? ++this.lastId,
        at: Date.now(),
        count: (before?.count ?? 0) + 1,
      },
      ...errors.filter((listed) => listed !== before),
    ]);
  }

  /**
   * Lists an exception of the client's own code: its name, message and stack in development, and a general line
   * otherwise. One that is listed already leaves the list as it is, without a count: a template that throws on
   * every check would otherwise cause the next check with each entry, without an end.
   */
  addClientError(error: unknown, development = isDevMode()): void {
    const added = {
      source: 'client',
      title: development && error instanceof Error ? error.name : 'unexpected failure',
      message: !development
        ? CLIENT_FAILURE
        : error instanceof Error
          ? error.message
          : String(error),
      fields: [],
      stackTrace: development && error instanceof Error ? error.stack : undefined,
    } as const;
    if (!this.find(added)) {
      this.listed.update((errors) => [
        { ...added, id: ++this.lastId, at: Date.now(), count: 1 },
        ...errors,
      ]);
    }
  }

  close(id: number): void {
    this.listed.update((errors) => errors.filter((error) => error.id !== id));
  }

  /** Drops every error, for a sign-out: they describe requests of the session that ended. */
  clear(): void {
    this.listed.set([]);
  }

  private find(
    error: Pick<ListedError, 'source' | 'title' | 'message' | 'request'>,
  ): ListedError | undefined {
    return this.listed().find(
      (listed) =>
        listed.source === error.source &&
        listed.title === error.title &&
        listed.message === error.message &&
        listed.request === error.request,
    );
  }
}

/**
 * An application's `ErrorHandler`: writes an uncaught exception to the console, as Angular's own does, and lists it.
 * A failed request that no caller handled is not listed here, since the interceptor has decided on it.
 */
@Injectable()
export class ListingErrorHandler extends ErrorHandler {
  private readonly list = inject(ErrorList);

  override handleError(error: unknown): void {
    super.handleError(error);
    if (!(error instanceof ApiError || error instanceof HttpErrorResponse)) {
      this.list.addClientError(error);
    }
  }
}
