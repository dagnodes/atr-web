import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiConfiguration } from '../../api/api-configuration';
import { createSession, deleteSession } from '../../api/functions';
import { CreateSessionResponse, DeleteSessionResponse } from '../../api/models';
import { unwrap } from './api-error';

/** The address of the key page, where a 401 sends the reader. */
export const SIGN_IN = '/sign-in';

/**
 * The browser's session. `signIn` posts the API key once and the service answers with an `HttpOnly` cookie, which
 * the browser sends on every later request and which no script reads; the key is not kept here.
 */
@Injectable({ providedIn: 'root' })
export class SessionApi {
  private readonly http = inject(HttpClient);
  private readonly rootUrl = inject(ApiConfiguration).rootUrl;

  signIn(apiKey: string): Observable<CreateSessionResponse> {
    return createSession(this.http, this.rootUrl, { body: { apiKey } }).pipe(
      unwrap<CreateSessionResponse>(),
    );
  }

  signOut(): Observable<DeleteSessionResponse> {
    return deleteSession(this.http, this.rootUrl).pipe(unwrap<DeleteSessionResponse>());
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
