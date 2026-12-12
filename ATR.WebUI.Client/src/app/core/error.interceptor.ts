import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, throwError } from 'rxjs';
import { createSession } from '../../api/functions';
import { SIGN_IN } from './session-api';

/**
 * A request that reached no server (status 0) or failed on it (5xx) opens `/error/:code`, keeping the address the
 * reader asked for. A 401 opens the key page with the address to come back to, since the session is missing or has
 * ended; the sign-in's own 401 is a refused key, which the key page shows. Every other 4xx is the page's to show:
 * a 400 or 410 on a cursor restarts the walk, a 404 names a report that does not exist. The error is rethrown in
 * every case, so the caller's own handling still runs.
 */
export const errorInterceptor: HttpInterceptorFn = (request, next) => {
  const router = inject(Router);
  return next(request).pipe(
    catchError((error: unknown) => {
      if (error instanceof HttpErrorResponse) {
        if (error.status === 0 || error.status >= 500) {
          void router.navigate(['/error', error.status], { skipLocationChange: true });
        } else if (error.status === 401 && !isSignIn(request.method, request.url)) {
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

function isSignIn(method: string, url: string): boolean {
  return method === 'POST' && url.endsWith(createSession.PATH);
}
