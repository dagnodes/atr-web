import { HttpErrorResponse, HttpInterceptorFn, HttpResponse } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { EMPTY, catchError, filter, takeUntil, tap, throwError } from 'rxjs';
import { createSession } from '../../api/functions';
import { SIGN_IN, SessionState } from './session-api';

/**
 * A request that reached no server (status 0) or failed on it (5xx) opens `/error/:code`, keeping the address the
 * reader asked for. A 401 opens the key page with the address to come back to, since the session is missing or has
 * ended; the session routes' own failures are the key page's and the header's to show. Every other 4xx is the
 * page's to show: a 400 or 410 on a cursor restarts the walk, a 404 names a report that does not exist. The error
 * is rethrown in every case, so the caller's own handling still runs.
 *
 * A 401 on the first request after an accepted sign-in means the browser did not send the session cookie, which
 * `SessionState.cookieNotKept` tells the key page; without it the page would ask for the key again and again.
 */
export const errorInterceptor: HttpInterceptorFn = (request, next) => {
  const router = inject(Router);
  const state = inject(SessionState);
  const session = request.url.endsWith(createSession.PATH);
  return next(request).pipe(
    // A sign-out ends the page's other requests, so none of them is answered after it with a renewed cookie. A
    // request made while the sign-out waits for its answer ends before it is sent: takeUntil hears `leaving` first.
    takeUntil(session ? EMPTY : state.leaving.pipe(filter((leaving) => leaving))),
    tap((event) => {
      if (event instanceof HttpResponse && !session) {
        state.awaitingFirstAnswer = false;
      }
    }),
    catchError((error: unknown) => {
      if (error instanceof HttpErrorResponse) {
        if (error.status === 0 || error.status >= 500) {
          void router.navigate(['/error', error.status], { skipLocationChange: true });
        } else if (error.status === 401 && !session) {
          if (state.awaitingFirstAnswer) {
            state.awaitingFirstAnswer = false;
            state.cookieNotKept.set(true);
          }
          const from = router.url;
          if (!from.startsWith(SIGN_IN)) {
            void router.navigate([SIGN_IN], {
              queryParams: from === '/' ? {} : { returnUrl: from },
            });
          }
        }
      }
      return throwError(() => error);
    }),
  );
};
