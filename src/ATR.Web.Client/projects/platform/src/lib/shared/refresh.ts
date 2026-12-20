import { InjectionToken } from '@angular/core';
import { Observable, interval } from 'rxjs';

/**
 * The ticks on which an open page reads its data again and moves its clock, so a change on the service's side shows
 * within a minute, and a page the service throttled (`THROTTLED`) reads again. A test provides a `Subject` to tick
 * by hand.
 */
export const REFRESH = new InjectionToken<Observable<unknown>>('REFRESH', {
  providedIn: 'root',
  factory: () => interval(60_000),
});

/**
 * The clock a page measures a wait by, in milliseconds: one that only moves forward at the rate of time. The
 * wall clock, by which a page shows when a report was checked, can be set back or ahead while a page is open, and
 * a wait measured by it would then last an hour or no time. A test provides a function over a number it moves.
 */
export const ELAPSED = new InjectionToken<() => number>('ELAPSED', {
  providedIn: 'root',
  factory: () => () => performance.now(),
});
