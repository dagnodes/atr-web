import { HttpErrorResponse, HttpInterceptorFn, HttpResponse } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { EMPTY, catchError, filter, takeUntil, tap, throwError } from 'rxjs';
import { createSession } from '../../api/functions';
import { isServiceBusyResponse } from './api-error';
import { PLATFORM_ROUTES } from './configuration';
import { SessionState } from './session-api';

/**
 * A request without a complete answer (status 0: no server was reached, or the answer's stream failed after a part
 * of it) or one that failed on the server (5xx) opens the error page with its status, keeping the address the reader
 * asked for, but for the 503 of a busy service (`isServiceBusyResponse`), which says nothing of the request and
 * is the page's to wait out. A 401 opens the key page with the address to come back to, since the session is missing or has ended;
 * the session routes' own failures are the key page's and the sign-out's to show. Every other 4xx is the page's to
 * show: a 400 or 410 on a cursor restarts the walk, a 404 names what does not exist. So is a 2xx whose JSON does not
 * parse, which arrives here as an error under its 2xx status (`isInvalidAnswer`). The error is rethrown in every
 * case, so the caller's own handling still runs. `PLATFORM_ROUTES` names both pages.
 *
 * A 401 on the first request after an accepted sign-in means the browser did not send the session cookie, which
 * `SessionState.cookieNotKept` tells the key page; without it the page would ask for the key again and again.
 */
export const errorInterceptor: HttpInterceptorFn = (request, next) => {
  const router = inject(Router);
  const routes = inject(PLATFORM_ROUTES);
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
        if (isServiceBusyResponse(error)) {
          // The page's to wait out, as a 429 is: it keeps what it shows and reads again on a refresh.
        } else if (error.status === 0 || error.status >= 500) {
          void router.navigate([routes.error, error.status], { skipLocationChange: true });
        } else if (error.status === 401 && !session) {
          if (state.awaitingFirstAnswer) {
            state.awaitingFirstAnswer = false;
            state.cookieNotKept.set(true);
          }
          const from = router.url;
          if (!from.startsWith(routes.signIn)) {
            void router.navigate([routes.signIn], {
              queryParams: from === routes.home ? {} : { returnUrl: from },
            });
          }
        }
      }
      return throwError(() => error);
    }),
  );
};
