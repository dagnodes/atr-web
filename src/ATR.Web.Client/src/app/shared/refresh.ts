import { InjectionToken } from '@angular/core';
import { Observable, interval } from 'rxjs';

/**
 * The ticks on which an open page reads the snapshot again and moves its clock, so a new run, a report turning
 * stale or a collection that stopped shows within a minute; the collector runs every 15 minutes. A test provides
 * a `Subject` to tick by hand.
 */
export const REFRESH = new InjectionToken<Observable<unknown>>('REFRESH', {
  providedIn: 'root',
  factory: () => interval(60_000),
});
