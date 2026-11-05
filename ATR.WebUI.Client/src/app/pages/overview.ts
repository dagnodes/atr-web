import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { GetAtrOverviewResponse } from '../../api/models';
import { ApiError } from '../core/api-error';
import { ReportsApi } from '../core/reports-api';
import { LastChecked } from '../shared/last-checked';
import { VerdictBadge } from '../shared/verdict-badge';

/** One tile per report: verdict, counts and when it was last checked. */
@Component({
  selector: 'app-overview',
  imports: [DatePipe, RouterLink, VerdictBadge, LastChecked],
  template: `
    @if (overview(); as overview) {
      <p class="mb-4 text-sm text-slate-600">
        {{ overview.atrVersion ?? 'ATR version unknown' }}
        @if (overview.collectedAt) {
          · snapshot of {{ overview.collectedAt | date: 'medium' }}
        } @else {
          · no snapshot collected yet
        }
      </p>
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
                @if (report.counts; as counts) {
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
              @if (report.errorCode) {
                <p class="mt-1 font-mono text-xs text-violet-800">{{ report.errorCode }}</p>
              }
              <p class="mt-2 text-xs">
                <app-last-checked
                  [at]="report.collectedAt"
                  [stale]="report.stale ?? false"
                  [now]="now"
                />
              </p>
            </a>
          </li>
        }
      </ul>
    } @else if (error(); as error) {
      <p class="text-rose-700">{{ error }}</p>
    } @else {
      <p class="text-slate-500">Loading…</p>
    }
  `,
})
export class OverviewPage {
  protected readonly overview = signal<GetAtrOverviewResponse | undefined>(undefined);
  protected readonly error = signal<string | undefined>(undefined);
  protected readonly now = Date.now();

  constructor() {
    inject(ReportsApi)
      .overview()
      .subscribe({
        next: (overview) => this.overview.set(overview),
        error: (error: unknown) =>
          this.error.set(error instanceof ApiError ? error.message : String(error)),
      });
  }
}
