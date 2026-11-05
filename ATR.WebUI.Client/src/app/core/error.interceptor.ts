import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, throwError } from 'rxjs';

/**
 * A request that reached no server (status 0) or failed on it (5xx) opens `/error/:code`, keeping the address the
 * reader asked for. A 4xx is the page's to show: a 400 or 410 on a cursor restarts the walk, a 404 names a report
 * that does not exist. The error is rethrown in every case, so the caller's own handling still runs.
 */
export const errorInterceptor: HttpInterceptorFn = (request, next) => {
  const router = inject(Router);
  return next(request).pipe(
    catchError((error: unknown) => {
      if (error instanceof HttpErrorResponse && (error.status === 0 || error.status >= 500)) {
        void router.navigate(['/error', error.status], { skipLocationChange: true });
      }
      return throwError(() => error);
    }),
  );
};
