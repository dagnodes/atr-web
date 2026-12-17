import { HttpClient } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { BehaviorSubject, Observable, defer, finalize, tap } from 'rxjs';
import { ApiConfiguration } from '../../api/api-configuration';
import { createSession, deleteSession } from '../../api/functions';
import { CreateSessionResponse, DeleteSessionResponse } from '../../api/models';
import { unwrap } from './api-error';

/** The address of the key page, where a 401 sends the reader. */
export const SIGN_IN = '/sign-in';

/**
 * What the page can know about a session it cannot see, since the cookie is `HttpOnly`.
 *
 * `awaitingFirstAnswer` holds from an accepted sign-in until the first request the service answers, so a 401 in
 * between means the browser did not send the cookie back, which the key page then says (`cookieNotKept`).
 *
 * `leaving` is true from the start of a sign-out until its answer. The interceptor ends this page's other requests
 * when it turns true and starts none while it is: an answer that renews the cookie and arrives after the sign-out's
 * answer would set the cookie again. A request from another tab is not this page's to end.
 */
@Injectable({ providedIn: 'root' })
export class SessionState {
  awaitingFirstAnswer = false;
  readonly cookieNotKept = signal(false);
  readonly leaving = new BehaviorSubject(false);
}

/**
 * The browser's session. `signIn` posts the API key once and the service answers with an `HttpOnly` cookie, which
 * the browser sends on every later request and which no script reads; the key is not kept here.
 */
@Injectable({ providedIn: 'root' })
export class SessionApi {
  private readonly http = inject(HttpClient);
  private readonly rootUrl = inject(ApiConfiguration).rootUrl;
  private readonly state = inject(SessionState);

  signIn(apiKey: string): Observable<CreateSessionResponse> {
    this.state.cookieNotKept.set(false);
    return createSession(this.http, this.rootUrl, { body: { apiKey } }).pipe(
      unwrap<CreateSessionResponse>(),
      tap(() => (this.state.awaitingFirstAnswer = true)),
    );
  }

  signOut(): Observable<DeleteSessionResponse> {
    return defer(() => {
      this.state.leaving.next(true);
      return deleteSession(this.http, this.rootUrl).pipe(unwrap<DeleteSessionResponse>());
    }).pipe(finalize(() => this.state.leaving.next(false)));
  }
}

/**
 * Where to go after a sign-in: `returnUrl` when it is a path of this application, and the overview otherwise.
 * The value comes from the address bar, so a link someone else wrote does not choose another site or the key page.
 */
export function returnPath(returnUrl: string | undefined): string {
  if (
    !returnUrl ||
    !returnUrl.startsWith('/') ||
    returnUrl.startsWith('//') ||
    returnUrl.includes('\\') ||
    returnUrl.startsWith(SIGN_IN)
  ) {
    return '/';
  }
  return returnUrl;
}

/**
 * The address a browser signs in at, for a sign-in the service refused under this page's host name: the page's own
 * scheme and port with the service's session host, or undefined when that is not a plain host name. The address is
 * shown as text and is not followed.
 */
export function signInAddress(sessionHost: string | undefined, page: Location): string | undefined {
  if (!sessionHost || !/^[a-z0-9]([a-z0-9.-]{0,251}[a-z0-9])?$/i.test(sessionHost)) {
    return undefined;
  }
  return `${page.protocol}//${sessionHost}${page.port ? ':' + page.port : ''}`;
}
