import { Component, DestroyRef, effect, inject, input, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Subscription } from 'rxjs';
import { AtrReportDetail, AtrSeverity, QueryAtrReportRecordsResponse } from '../../api/models';
import { ApiError } from '../core/api-error';
import { ReportsApi } from '../core/reports-api';
import { LastChecked } from '../shared/last-checked';
import { RawText } from '../shared/raw-text';
import { VerdictBadge } from '../shared/verdict-badge';

const PAGE_SIZE = 50;
const SEVERITIES: AtrSeverity[] = ['attention', 'unreadable', 'info', 'ok'];

/**
 * `/report/:name`. A records report is a table read one page at a time: the page keeps the cursor of every page it
 * has shown, so "previous" re-reads a page of the same snapshot. A cursor the service refuses (400 on `cursor`, or
 * 410 once its snapshot is pruned) restarts the walk at the first page of the current snapshot.
 */
@Component({
  selector: 'app-report',
  imports: [RouterLink, VerdictBadge, LastChecked, RawText],
  template: `
    <a routerLink="/" class="text-sm text-sky-700 underline">Overview</a>
    @if (detail(); as report) {
      <div class="mt-2 flex flex-wrap items-center gap-3">
        <h2 class="text-lg font-semibold text-slate-900">{{ report.name }}</h2>
        <app-verdict-badge [verdict]="report.verdict" />
        <span class="text-sm"
          ><app-last-checked [at]="report.collectedAt" [stale]="report.stale ?? false" [now]="now"
        /></span>
        @if (report.exitCode !== null && report.exitCode !== undefined) {
          <span class="text-sm text-slate-500">exit {{ report.exitCode }}</span>
        }
        @if (report.errorCode) {
          <span class="font-mono text-sm text-violet-800">{{ report.errorCode }}</span>
        }
      </div>
      @if (report.command) {
        <p class="mt-1 break-all font-mono text-xs text-slate-500">{{ report.command }}</p>
      }
      @if (report.stderr) {
        <h3 class="mt-4 text-sm font-semibold text-slate-700">Standard error</h3>
        <pre class="mt-1 overflow-x-auto rounded bg-rose-50 p-3 text-xs text-rose-900">{{
          report.stderr
        }}</pre>
      }
      @if (report.kind === 'text') {
        @if (report.text) {
          <pre class="mt-4 overflow-x-auto rounded border border-slate-200 bg-white p-3 text-xs">{{
            report.text
          }}</pre>
        } @else {
          <p class="mt-4 text-slate-500">The command wrote nothing to standard output.</p>
        }
      } @else {
        <div class="mt-4 flex flex-wrap items-center gap-2 text-sm">
          <label for="severity" class="text-slate-700">Severity</label>
          <select
            id="severity"
            class="rounded border border-slate-300 px-2 py-1"
            (change)="filter($event)"
          >
            <option value="" [selected]="!severity()">all</option>
            @for (option of severities; track option) {
              <option [value]="option" [selected]="severity() === option">{{ option }}</option>
            }
          </select>
          @if (notice(); as notice) {
            <span class="text-amber-800">{{ notice }}</span>
          }
        </div>
        @if (page(); as page) {
          @if (page.items.length === 0) {
            <p class="mt-4 text-slate-500">No records.</p>
          } @else {
            <div class="mt-3 overflow-x-auto">
              <table class="w-full border-collapse text-left text-sm">
                <thead class="border-b border-slate-300 text-xs uppercase text-slate-500">
                  <tr>
                    <th class="p-2">Severity</th>
                    <th class="p-2">Finding</th>
                    <th class="p-2">Type</th>
                    <th class="p-2">Operator</th>
                    <th class="p-2">Subject</th>
                    <th class="p-2">Item</th>
                    <th class="p-2">Detail</th>
                  </tr>
                </thead>
                <tbody>
                  @for (record of page.items; track record.recordId) {
                    <tr class="border-b border-slate-100 align-top">
                      <td class="p-2" [title]="record.code">
                        {{ record.severity }}
                        @if (record.severityRaw) {
                          <span class="text-xs text-slate-500">({{ record.severityRaw }})</span>
                        }
                      </td>
                      <td class="p-2 font-mono text-xs">{{ record.finding }}</td>
                      <td class="p-2 text-xs">{{ record.subjectType }}</td>
                      <td class="p-2 text-xs">
                        @if (record.operator; as operator) {
                          <app-raw-text [value]="operator" />
                        }
                      </td>
                      <td class="p-2 text-xs"><app-raw-text [value]="record.subject" /></td>
                      <td class="p-2 text-xs">
                        @for (component of record.item; track $index) {
                          <span class="mr-1 inline-block rounded bg-slate-100 px-1"
                            ><app-raw-text [value]="component"
                          /></span>
                        }
                      </td>
                      <td class="p-2">{{ record.detail }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
          <div class="mt-3 flex items-center gap-3 text-sm">
            <button
              type="button"
              class="rounded border border-slate-300 px-3 py-1 disabled:opacity-40"
              [disabled]="trail().length === 0"
              (click)="previous()"
            >
              Previous
            </button>
            <span class="text-slate-500">page {{ trail().length + 1 }}</span>
            <button
              type="button"
              class="rounded border border-slate-300 px-3 py-1 disabled:opacity-40"
              [disabled]="!page.hasMore"
              (click)="next(page)"
            >
              Next
            </button>
          </div>
        } @else if (!error()) {
          <p class="mt-4 text-slate-500">Loading records…</p>
        }
      }
    } @else if (!error()) {
      <p class="mt-4 text-slate-500">Loading…</p>
    }
    @if (error(); as error) {
      <p class="mt-4 text-rose-700">{{ error }}</p>
    }
  `,
})
export class ReportPage {
  readonly name = input.required<string>();

  private readonly api = inject(ReportsApi);
  protected readonly now = Date.now();
  protected readonly severities = SEVERITIES;
  protected readonly detail = signal<AtrReportDetail | undefined>(undefined);
  protected readonly page = signal<QueryAtrReportRecordsResponse | undefined>(undefined);
  protected readonly severity = signal<AtrSeverity | undefined>(undefined);
  /** The cursors of the pages before the one shown; empty on the first page. */
  protected readonly trail = signal<(string | undefined)[]>([]);
  protected readonly notice = signal<string | undefined>(undefined);
  protected readonly error = signal<string | undefined>(undefined);
  private cursor: string | undefined;
  private detailRequest?: Subscription;
  private pageRequest?: Subscription;

  constructor() {
    effect(() => {
      const name = this.name();
      untracked(() => this.open(name));
    });
    inject(DestroyRef).onDestroy(() => {
      this.detailRequest?.unsubscribe();
      this.pageRequest?.unsubscribe();
    });
  }

  protected filter(event: Event): void {
    const value = (event.target as HTMLSelectElement).value;
    this.severity.set(value === '' ? undefined : (value as AtrSeverity));
    this.restart(undefined);
  }

  protected next(page: QueryAtrReportRecordsResponse): void {
    if (page.nextCursor) {
      this.trail.update((trail) => [...trail, this.cursor]);
      this.load(page.nextCursor);
    }
  }

  protected previous(): void {
    const trail = this.trail();
    if (trail.length > 0) {
      this.trail.set(trail.slice(0, -1));
      this.load(trail[trail.length - 1]);
    }
  }

  private open(name: string): void {
    this.detail.set(undefined);
    this.page.set(undefined);
    this.error.set(undefined);
    this.severity.set(undefined);
    this.detailRequest?.unsubscribe();
    this.detailRequest = this.api.report(name).subscribe({
      next: ({ report }) => {
        this.detail.set(report);
        if (report.kind === 'records') {
          this.restart(undefined);
        }
      },
      error: (error: unknown) => this.fail(error),
    });
  }

  private restart(notice: string | undefined): void {
    this.trail.set([]);
    this.notice.set(notice);
    this.load(undefined);
  }

  private load(cursor: string | undefined): void {
    this.cursor = cursor;
    this.pageRequest?.unsubscribe();
    this.pageRequest = this.api
      .records(this.name(), {
        limit: PAGE_SIZE,
        severity: cursor ? undefined : this.severity(),
        cursor,
      })
      .subscribe({
        next: (page) => this.page.set(page),
        error: (error: unknown) => {
          if (
            error instanceof ApiError &&
            cursor !== undefined &&
            (error.status === 410 || error.fieldError('cursor'))
          ) {
            this.restart(
              'A newer snapshot replaced the one these pages came from; showing its first page.',
            );
            return;
          }
          this.fail(error);
        },
      });
  }

  private fail(error: unknown): void {
    if (error instanceof ApiError && error.status === 404) {
      this.error.set('No report has this name.');
    } else if (error instanceof ApiError && error.status >= 400 && error.status < 500) {
      this.error.set(error.message);
    }
    // Status 0 and 5xx open the error page through the interceptor.
  }
}
