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
