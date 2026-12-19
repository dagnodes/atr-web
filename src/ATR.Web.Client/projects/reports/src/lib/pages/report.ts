import {
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  input,
  signal,
  untracked,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import {
  ApiError,
  PagePosition,
  Pager,
  REFRESH,
  THROTTLED,
  isThrottled,
  ownValue,
} from '@dagnodes/atr-web-platform';
import { Subscription } from 'rxjs';
import {
  AtrReportDetail,
  AtrRecordSeverity,
  QueryAtrReportRecordsResponse,
} from '../../api/models';
import { ReportsApi } from '../core/reports-api';
import { LastChecked } from '../shared/last-checked';
import { RawText } from '../shared/raw-text';
import { VerdictBadge } from '../shared/verdict-badge';

const PAGE_SIZE = 50;
/**
 * The filter's options in the order shown, each severity with its label. A token added to the generated union does
 * not compile until it has an entry here, and `filter` refuses a value that is not a key of this record.
 */
const SEVERITIES: Record<AtrRecordSeverity, string> = {
  attention: 'attention',
  unreadable: 'unreadable',
  info: 'info',
  ok: 'ok',
};
const NEWER_SNAPSHOT =
  'A newer snapshot replaced the one these pages came from; showing its first page.';
const OTHER_FILTER = 'The records below are those of the filter before this one.';
const NOT_COLLECTED = 'This report has not been collected yet.';
const OUTPUT_UNAVAILABLE = 'The output of this capture is not available; its verdict says why.';

/** One page of records to read: the report whose snapshot it is of, and the walk's state once it is shown. */
interface RecordsRead {
  report: AtrReportDetail;
  severity: AtrRecordSeverity | undefined;
  /** The page's place in the walk, which the pager moves to once the page is shown. */
  position: PagePosition;
  notice: string | undefined;
}

/** A read of the page: the report, with the notice of a walk to restart, or one page of its records. */
type Read = { read: 'report'; restart: string | undefined } | ({ read: 'records' } & RecordsRead);

/**
 * `/report/:name`. A records report is a table read one page at a time from the snapshot of the report shown: every
 * request names that `snapshot`, and the platform's pager keeps the cursor of every page shown, so "previous" re-reads
 * a page of the same snapshot. On a `REFRESH` tick the page reads the report again; a newer snapshot restarts the
 * walk at its first page, as does a request the service refuses (400 on `cursor` or `snapshot`, which the page names
 * to the pager, or 410 once the snapshot is pruned). A read the service refuses with a 429 leaves what is shown, under
 * a line that says so; the next tick sends that read again, as it was asked for, and a tick while it is on its way
 * sends nothing. A refused page is dropped once a report read names another snapshot than the page's, or none.
 *
 * The records' actions wait for a report that names its snapshot: before the report's first capture the filter is
 * disabled and sends nothing, so a page is never read from a capture the report shown does not name.
 *
 * The filter the reader selects and the filter of the page shown are two values. They differ while the first page
 * of a new filter is on its way, and for as long as the service refuses it: the page shown is then the filter
 * before, which a line says, and its "previous" and "next" would walk that filter under the new one's name, so
 * both are disabled.
 */
@Component({
  selector: 'app-report',
  imports: [RouterLink, VerdictBadge, LastChecked, RawText],
  template: `
    <a routerLink="/" class="text-sm text-sky-700 underline">Overview</a>
    @if (throttled()) {
      <p role="status" class="mt-2 text-sm text-amber-800">{{ throttledNotice }}</p>
    }
    @if (detail(); as report) {
      <div class="mt-2 flex flex-wrap items-center gap-3">
        <h2 class="text-lg font-semibold text-slate-900">{{ report.name }}</h2>
        <app-verdict-badge [verdict]="report.verdict" />
        <span class="text-sm"
          ><app-last-checked
            [at]="report.collectedAt"
            [stale]="report.stale"
            [captured]="!!report.snapshotId"
            [now]="now()"
        /></span>
        @if (report.atrVersion) {
          <span class="text-sm text-slate-500">{{ report.atrVersion }}</span>
        }
        @if (report.exitCode !== null && report.exitCode !== undefined) {
          <span class="text-sm text-slate-500">exit {{ report.exitCode }}</span>
        }
        @if (report.snapshotErrorCode) {
          <span class="font-mono text-sm text-violet-800">{{ report.snapshotErrorCode }}</span>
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
        } @else if (report.text === '') {
          <p class="mt-4 text-slate-500">The command wrote nothing to standard output.</p>
        } @else if (!report.snapshotId) {
          <p class="mt-4 text-slate-500">{{ notCollected }}</p>
        } @else {
          <p class="mt-4 text-slate-500">{{ outputUnavailable }}</p>
        }
      } @else {
        <div class="mt-4 flex flex-wrap items-center gap-2 text-sm">
          <label for="severity" class="text-slate-700">Severity</label>
          <select
            id="severity"
            class="rounded border border-slate-300 px-2 py-1 disabled:opacity-40"
            [disabled]="!report.snapshotId"
            (change)="filter($event)"
          >
            <option value="" [selected]="!severity()">all</option>
            @for (option of severities; track option[0]) {
              <option [value]="option[0]" [selected]="severity() === option[0]">
                {{ option[1] }}
              </option>
            }
          </select>
          @if (notice(); as notice) {
            <span class="text-amber-800">{{ notice }}</span>
          }
          @if (otherFilter()) {
            <span class="text-amber-800">{{ otherFilterNotice }}</span>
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
              [disabled]="!pager.hasPrevious() || otherFilter()"
              (click)="previous()"
            >
              Previous
            </button>
            <span class="text-slate-500">page {{ pager.pageNumber() }}</span>
            <button
              type="button"
              class="rounded border border-slate-300 px-3 py-1 disabled:opacity-40"
              [disabled]="!page.hasMore || otherFilter()"
              (click)="next(page)"
            >
              Next
            </button>
          </div>
        } @else if (!report.snapshotId) {
          <p class="mt-4 text-slate-500">{{ notCollected }}</p>
        } @else if (!error() && !throttled()) {
          <p class="mt-4 text-slate-500">Loading records…</p>
        }
      }
    } @else if (!error() && !throttled()) {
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
  protected readonly now = signal(Date.now());
  protected readonly severities = Object.entries(SEVERITIES);
  /** The report shown; for a records report, it and `page` are always of one snapshot. */
  protected readonly detail = signal<AtrReportDetail | undefined>(undefined);
  protected readonly page = signal<QueryAtrReportRecordsResponse | undefined>(undefined);
  /** The filter the reader selected, which the next first page is read with. */
  protected readonly severity = signal<AtrRecordSeverity | undefined>(undefined);
  /** The filter `page` was read with. */
  private readonly shownSeverity = signal<AtrRecordSeverity | undefined>(undefined);
  /** True while the page shown is of another filter than the one selected. */
  protected readonly otherFilter = computed(
    () => this.page() !== undefined && this.severity() !== this.shownSeverity(),
  );
  protected readonly otherFilterNotice = OTHER_FILTER;
  protected readonly notCollected = NOT_COLLECTED;
  protected readonly outputUnavailable = OUTPUT_UNAVAILABLE;
  /** The walk over the records of the snapshot shown; a refused `snapshot` pin restarts it as a refused cursor does. */
  protected readonly pager = new Pager(['snapshot']);
  protected readonly notice = signal<string | undefined>(undefined);
  protected readonly error = signal<string | undefined>(undefined);
  /**
   * The one read the service refused with a 429, kept with what the next refresh tick needs to send it again. It
   * stays until that read is answered or the reader asks for something else, and the notice shows for as long.
   */
  private readonly refused = signal<Read | undefined>(undefined);
  protected readonly throttled = computed(() => this.refused() !== undefined);
  protected readonly throttledNotice = THROTTLED;
  private detailRequest?: Subscription;
  private pageRequest?: Subscription;

  constructor() {
    // Angular reuses the component from one report to the next; a new name opens that report.
    effect(() => {
      this.name();
      untracked(() => this.open());
    });
    inject(REFRESH)
      .pipe(takeUntilDestroyed())
      .subscribe(() => {
        this.now.set(Date.now());
        const refused = this.refused();
        // One request for the tick while the service is limiting them: the read that was refused. A read still on
        // its way is left to finish, since sending it again would cancel it, and a read slower than a tick would
        // then never be answered.
        if (refused?.read === 'records') {
          if (!inFlight(this.pageRequest)) {
            this.loadRecordsPage(refused, true);
          }
        } else if (refused) {
          if (!inFlight(this.detailRequest)) {
            this.loadReportDetail(refused.restart, true);
          }
        } else if (!inFlight(this.detailRequest)) {
          this.loadReportDetail(undefined);
        }
      });
    inject(DestroyRef).onDestroy(() => {
      this.detailRequest?.unsubscribe();
      this.pageRequest?.unsubscribe();
    });
  }

  protected filter(event: Event): void {
    const select = event.target as HTMLSelectElement;
    const value = select.value;
    // The value is the element's, which a script or an extension can set to an option the page did not render. For
    // a value that is not a severity, the filter stays, no request is sent, and the element shows the filter again.
    // So it is for an element left without a selection, by a value none of its options has: its value then reads as
    // the empty string, which is the option "all".
    if (select.selectedIndex < 0 || (value !== '' && !isSeverity(value))) {
      select.value = this.severity() ?? '';
      return;
    }
    const severity = value === '' ? undefined : value;
    this.severity.set(severity);
    // A report without a snapshot has no records to filter; its first capture is read with the filter selected.
    const report = this.detail();
    if (report?.snapshotId) {
      this.loadRecordsPage({
        report,
        severity,
        position: this.pager.first(),
        notice: undefined,
      });
    }
  }

  protected next(page: QueryAtrReportRecordsResponse): void {
    const report = this.detail();
    if (report && page.nextCursor && !this.otherFilter()) {
      this.loadRecordsPage({
        report,
        severity: this.shownSeverity(),
        position: this.pager.next(page.nextCursor),
        notice: this.notice(),
      });
    }
  }

  protected previous(): void {
    const report = this.detail();
    const position = this.pager.previous();
    if (report && position && !this.otherFilter()) {
      this.loadRecordsPage({
        report,
        severity: this.shownSeverity(),
        position,
        notice: this.notice(),
      });
    }
  }

  private open(): void {
    this.detailRequest?.unsubscribe();
    this.pageRequest?.unsubscribe();
    this.detail.set(undefined);
    this.page.set(undefined);
    this.error.set(undefined);
    this.refused.set(undefined);
    this.severity.set(undefined);
    this.shownSeverity.set(undefined);
    this.pager.reset();
    this.notice.set(undefined);
    this.loadReportDetail(undefined);
  }

  /**
   * Reads the report's latest capture. A records report of another snapshot than the one shown
   * replaces it once its first page arrives; `restart` restarts the walk even on the same snapshot, with that notice.
   * `resending` is true for the refused read the tick sends again, which stays the refused read until it is answered.
   */
  private loadReportDetail(restart: string | undefined, resending = false): void {
    this.detailRequest?.unsubscribe();
    if (!resending) {
      this.refused.set(undefined);
    }
    this.detailRequest = this.api.report(this.name()).subscribe({
      next: ({ report }) => {
        this.now.set(Date.now());
        // A refused page of records is still to be sent again while its snapshot is the report's: this answer is
        // not that page's. Once the report names another snapshot, or none, the page and its resend in flight are
        // dropped: the service still reads a snapshot a request names after `current` stops linking to it, and the
        // page would bring back what this answer replaced.
        const refused = this.refused();
        if (refused?.read === 'report') {
          this.refused.set(undefined);
        } else if (refused?.read === 'records' && refused.report.snapshotId !== report.snapshotId) {
          this.pageRequest?.unsubscribe();
          this.refused.set(undefined);
        }
        const shown = this.detail();
        if (report.kind !== 'records' || !report.snapshotId) {
          this.pageRequest?.unsubscribe();
          this.page.set(undefined);
          this.pager.reset();
          this.detail.set(report);
        } else if (restart !== undefined || shown?.snapshotId !== report.snapshotId) {
          this.loadRecordsPage({
            report,
            severity: this.severity(),
            position: this.pager.first(),
            notice: restart ?? (shown?.snapshotId ? NEWER_SNAPSHOT : undefined),
          });
        } else {
          this.detail.set(report);
        }
      },
      error: (error: unknown) => {
        if (isThrottled(error)) {
          // The restart is kept with the read: the next tick must still leave a walk the service refused. A
          // refused page of records stays the read to send again, since a tick sends one.
          if (this.refused()?.read !== 'records') {
            this.refused.set({ read: 'report', restart });
          }
          return;
        }
        this.fail(error);
      },
    });
  }

  /** Reads one page of a report's snapshot; the page, the report and the walk's state are shown together. */
  private loadRecordsPage(read: RecordsRead, resending = false): void {
    const { report, severity, position, notice } = read;
    const { cursor } = position;
    this.pageRequest?.unsubscribe();
    if (!resending) {
      this.refused.set(undefined);
    }
    this.pageRequest = this.api
      .records(report.name, {
        limit: PAGE_SIZE,
        snapshot: report.snapshotId ?? undefined,
        // A cursor carries the filter of the walk it belongs to.
        severity: cursor ? undefined : severity,
        cursor,
      })
      .subscribe({
        next: (page) => {
          this.detail.set(report);
          this.pager.show(position);
          this.shownSeverity.set(severity);
          this.notice.set(notice);
          this.page.set(page);
          this.refused.set(undefined);
          this.error.set(undefined);
        },
        error: (error: unknown) => {
          if (isThrottled(error)) {
            this.refused.set({
              read: 'records',
              report,
              severity,
              position,
              notice,
            });
            return;
          }
          if (this.pager.restarts(error)) {
            this.loadReportDetail(NEWER_SNAPSHOT);
            return;
          }
          this.fail(error);
        },
      });
  }

  private fail(error: unknown): void {
    this.refused.set(undefined);
    if (error instanceof ApiError && error.status === 404) {
      this.error.set('No report has this name.');
    } else if (error instanceof ApiError && error.status >= 400 && error.status < 500) {
      this.error.set(error.message);
    }
    // Status 0 and 5xx open the error page through the interceptor.
  }
}

/** True for a token of the filter's options, read as an own property of their record. */
function isSeverity(value: string): value is AtrRecordSeverity {
  return ownValue(SEVERITIES, value) !== undefined;
}

/** True while a request has been sent and not yet answered. */
function inFlight(request: Subscription | undefined): boolean {
  return request !== undefined && !request.closed;
}
