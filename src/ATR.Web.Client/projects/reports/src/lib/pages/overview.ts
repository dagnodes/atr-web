import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import {
  ApiError,
  ELAPSED,
  INVALID_ANSWER,
  REFRESH,
  REFRESH_FAILED,
  Refusal,
  hasUnexpiredWait,
  isInvalidAnswer,
  toRefusal,
} from '@dagnodes/atr-web-platform';
import { Subscription } from 'rxjs';
import { GetAtrOverviewResponse } from '../../api/models';
import { ReportsApi } from '../core/reports-api';
import { LastChecked } from '../shared/last-checked';
import { isKnownKind } from '../shared/report-kind';
import { VerdictBadge } from '../shared/verdict-badge';

/**
 * One tile per report: verdict, counts, when it was last checked and the ATR version of that check, read again on
 * every `REFRESH` tick. Each report is captured on its own, so each tile states its own time and version.
 *
 * The page has one read and one state for how it last ended without an overview: refused for the moment, by the
 * quota (a 429) or by a busy service (a 503 `ServiceBusy`), or failed with a line. Either takes the other's place
 * and the next overview clears it, so the page never shows the line of a read before the last. Tiles already shown
 * stay under the line, which then says they are from the answer before; the next tick reads again, and a tick that
 * comes before a busy service's `Retry-After` has passed does not. The wait is the refusal's and is measured by the
 * `ELAPSED` clock, so it ends with the read's answer and a wall clock that is set does not change it.
 */
@Component({
  selector: 'app-overview',
  imports: [RouterLink, VerdictBadge, LastChecked],
  template: `
    @if (waitNotice(); as notice) {
      <p role="status" class="mb-4 text-sm text-amber-800">{{ notice }}</p>
    }
    @if (overview(); as overview) {
      @if (failure(); as failure) {
        <p role="alert" class="mb-4 text-sm text-rose-700">{{ refreshFailed }} {{ failure }}</p>
      }
      <ul class="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
        @for (report of overview.reports; track report.name) {
          <li>
            <a
              [routerLink]="['/report', report.name]"
              class="block rounded-lg border bg-white p-4 hover:border-slate-400"
              [class.border-amber-400]="report.stale"
              [class.border-slate-200]="!report.stale"
            >
              <div class="flex items-center justify-between gap-2">
                <h2 class="font-semibold text-slate-900">{{ report.name }}</h2>
                <app-verdict-badge [verdict]="report.verdict" />
              </div>
              <p class="mt-2 text-sm text-slate-700">
                @if (!isKnownKind(report.kind)) {
                  kind {{ report.kind }}, which this client does not know
                } @else if (report.counts; as counts) {
                  {{ counts.attention }} attention · {{ counts.unreadable }} unreadable ·
                  {{ counts.info }} info · {{ counts.ok }} ok
                } @else if (report.kind === 'text') {
                  text report
                } @else if (report.verdict === 'notCollected') {
                  not collected
                } @else {
                  no counts
                }
              </p>
              @if (report.snapshotErrorCode) {
                <p class="mt-1 font-mono text-xs text-violet-800">{{ report.snapshotErrorCode }}</p>
              }
              <p class="mt-2 text-xs">
                <app-last-checked
                  [at]="report.collectedAt"
                  [stale]="report.stale"
                  [captured]="!!report.snapshotId"
                  [now]="now()"
                />
              </p>
              @if (report.atrVersion) {
                <p class="mt-1 text-xs text-slate-500">{{ report.atrVersion }}</p>
              }
            </a>
          </li>
        }
      </ul>
    } @else if (failure(); as failure) {
      <p class="text-rose-700">{{ failure }}</p>
    } @else if (!waitNotice()) {
      <p class="text-slate-500">Loading…</p>
    }
  `,
})
export class OverviewPage {
  private readonly api = inject(ReportsApi);
  protected readonly overview = signal<GetAtrOverviewResponse | undefined>(undefined);
  private readonly elapsed = inject(ELAPSED);
  /**
   * How the last read ended when it brought no overview: a refusal the page waits out, and a failure's line
   * otherwise.
   */
  private readonly unanswered = signal<{ refusal: Refusal } | { line: string } | undefined>(
    undefined,
  );
  private readonly refusal = computed(() => {
    const unanswered = this.unanswered();
    return unanswered !== undefined && 'refusal' in unanswered ? unanswered.refusal : undefined;
  });
  protected readonly waitNotice = computed(() => this.refusal()?.notice);
  protected readonly failure = computed(() => {
    const unanswered = this.unanswered();
    return unanswered !== undefined && 'line' in unanswered ? unanswered.line : undefined;
  });
  protected readonly refreshFailed = REFRESH_FAILED;
  protected readonly isKnownKind = isKnownKind;
  protected readonly now = signal(Date.now());
  private request?: Subscription;

  constructor() {
    this.load();
    inject(REFRESH)
      .pipe(takeUntilDestroyed())
      .subscribe(() => {
        this.now.set(Date.now());
        if (!hasUnexpiredWait(this.elapsed(), this.refusal())) {
          this.load();
        }
      });
    inject(DestroyRef).onDestroy(() => this.request?.unsubscribe());
  }

  /** Reads the overview unless a read is still in flight; the tiles shown stay until the answer arrives. */
  private load(): void {
    if (this.request && !this.request.closed) {
      return;
    }
    this.request = this.api.overview().subscribe({
      next: (overview) => {
        this.now.set(Date.now());
        this.overview.set(overview);
        this.unanswered.set(undefined);
      },
      error: (error: unknown) => this.unanswered.set(unansweredBy(error, this.elapsed())),
    });
  }
}

/**
 * What the page keeps of a read that failed. A 2xx that is no answer has the platform's line and not its own message:
 * "The request failed with status 200." names a status that is not what failed.
 */
function unansweredBy(error: unknown, elapsed: number): { refusal: Refusal } | { line: string } {
  const refusal = toRefusal(error, elapsed);
  if (refusal !== undefined) {
    return { refusal };
  }
  if (isInvalidAnswer(error)) {
    return { line: INVALID_ANSWER };
  }
  return { line: error instanceof ApiError ? error.message : String(error) };
}
