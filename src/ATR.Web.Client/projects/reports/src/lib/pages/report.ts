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
  ELAPSED,
  INVALID_ANSWER,
  PagePosition,
  Pager,
  REFRESH,
  REFRESH_FAILED,
  Refusal,
  getLatestNotice,
  hasUnexpiredWait,
  isInvalidAnswer,
  ownValue,
  toRefusal,
} from '@dagnodes/atr-web-platform';
import { Subscription, finalize } from 'rxjs';
import {
  AtrRecordSeverity,
  AtrRecordSeverityCounts,
  AtrReportDetail,
  AtrReportSummary,
  AtrReportVerdict,
  QueryAtrReportRecordsResult,
} from '../../api/models';
import { QueryAtrReportRecords$Params } from '../../api/fn/reports/query-atr-report-records';
import { ReportsApi } from '../core/reports-api';
import { LastChecked } from '../shared/last-checked';
import { RawText } from '../shared/raw-text';
import { isKnownKind } from '../shared/report-kind';
import { VerdictBadge } from '../shared/verdict-badge';

const PAGE_SIZE = 50;
/**
 * The pin's name in the errors of a refused request: the parameter as the request's class has it. The compiler checks
 * it against the API.
 */
const SNAPSHOT_FIELD: Capitalize<keyof QueryAtrReportRecords$Params> = 'Snapshot';
/** The form of a snapshot's id, as the contract states it for the `snapshot` parameter of a records request. */
const SNAPSHOT_ID = /^[0-9]{8}T[0-9]{6}Z$/;
/**
 * The filter's options in the order shown, each severity with its label. A token added to the generated union does
 * not compile until it has an entry here, and `applySeverityFilter` refuses a value that is not a key of this
 * record.
 */
const SEVERITIES: Record<AtrRecordSeverity, string> = {
  Attention: 'attention',
  Unreadable: 'unreadable',
  Info: 'info',
  Ok: 'ok',
};
/**
 * The members of a report's counts, one for each severity under its name in camelCase. The record is checked against
 * the severities and against the counts, so one the contract adds to either does not compile until it is here, and
 * is then compared with the others.
 */
const COUNT_NAMES = Object.keys({
  attention: true,
  unreadable: true,
  info: true,
  ok: true,
} satisfies Record<Uncapitalize<AtrRecordSeverity>, true> satisfies Record<
  keyof AtrRecordSeverityCounts,
  true
>) as (keyof AtrRecordSeverityCounts)[];

/**
 * Whether a property of a report's summary states what was captured, and so is compared between a report and its
 * records. `stale` is not: it moves with the clock. A property the contract adds does not compile until it is
 * listed here.
 */
const COMPARED_SUMMARY_FIELDS: Record<keyof AtrReportSummary, boolean> = {
  name: true,
  kind: true,
  snapshotId: true,
  collectedAt: true,
  atrVersion: true,
  exitCode: true,
  verdict: true,
  snapshotErrorCode: true,
  counts: true,
  stale: false,
};

/** Whether a verdict states what a report's records say, so that the records are there to load. */
const VERDICTS_WITH_RECORDS: Record<AtrReportVerdict, boolean> = {
  Clean: true,
  Attention: true,
  Unreadable: true,
  UsageError: false,
  Failed: false,
  NotCollected: false,
  Malformed: false,
};

const NEWER_CAPTURE = 'A newer capture is available. Showing its first page.';
const SAME_CAPTURE = 'Showing the first page of this capture again.';
const OTHER_FILTER = 'The records below are those of the filter before this one.';
const DISAGREEMENT =
  'The report and its records describe different states. The page will retry within a minute.';
const NO_SUCH_REPORT = 'No report has this name.';
const NO_RECORDS = 'No records.';
const NO_MATCH = 'No records match this filter.';
const NOT_COLLECTED = 'This report has not been collected yet.';
const OUTPUT_UNAVAILABLE = 'The output of this capture is not available; its verdict says why.';
const STREAM_TOO_LARGE = "A captured stream exceeds the service's size limit.";
const RECORDS_UNAVAILABLE = 'Records are unavailable.';
const RELOAD_ON_REFRESH = 'Records will reload on the next refresh.';

/** A records report whose records the page can load, of which there may be none (`isQueryableRecordsReport`). */
type QueryableRecordsReport = AtrReportDetail & {
  snapshotId: string;
  counts: AtrRecordSeverityCounts;
};

/** A page of records to load: the snapshot it is pinned to, its filter and its place in the walk. */
interface RecordsPageRequest {
  snapshot: string;
  severity: AtrRecordSeverity | undefined;
  /** The page's place in the walk, which the pager moves to once the page is shown. */
  position: PagePosition;
}

/**
 * The request for a page that has no answer yet. `retryReason` is set once a tick is to send it again: `refused`
 * after a 429 or the 503 of a busy service, and `interrupted` after a request that ended without an answer, as the
 * interceptor ends a page's requests when a sign-out starts.
 */
interface PendingRecordsRequest {
  request: RecordsPageRequest;
  retryReason: 'refused' | 'interrupted' | undefined;
  /** The refusal of a `refused` read: its notice and its wait, which are this read's until it is answered. */
  refusal?: Refusal;
}

/** The rows shown: a page, the filter it was read with, and what the page says of the rows it took the place of. */
interface DisplayedRecordsPage {
  page: QueryAtrReportRecordsResult;
  severity: AtrRecordSeverity | undefined;
  notice: string | undefined;
}

/**
 * `/report/:name`. The page holds two answers, each from a read of its own: the report, which is the latest one the
 * service answered, and for a records report the rows of one page of it. **Rows are shown only under a report they
 * agree with** (`matchesReportState`: every property of the summary but `stale`), so a badge never stands over the
 * rows of another state of the report.
 *
 * A report is shown when it arrives, whatever its verdict. One that disagrees with the report before it ends what
 * the page held of that report's records: the rows, the walk, their failure, and the page read in flight or due
 * again. A report whose records can be loaded (`isQueryableRecordsReport`) and that has no rows shown then has its
 * first page asked for, under the filter selected, unless a page of it is already asked for. A page is compared
 * when it arrives, with the report shown then and not with the one it was asked under: it never sets the report,
 * and one that disagrees is a failed read that leaves no rows.
 *
 * Every records request names the `snapshot` of the report shown, and the platform's pager keeps the cursor of every
 * page shown, so "previous" reads a page of the same snapshot again. A refused cursor or pin (a 410; a 400 that names
 * `Cursor` or `Snapshot`) ends the walk. After a read that carried a cursor the report is read again at once and its
 * first page follows; a first page whose pin is refused shows its failure and waits for the tick, since reading again
 * at once would repeat for as long as the service refuses.
 *
 * On a `REFRESH` tick the page sends one request: the page read that is due again, or else the report. A 429, and
 * the 503 of a busy service, leaves what is shown under a line that says so, and the read it refused is due again
 * until its own answer arrives: the report's until a report is answered, and a page's until that page is answered,
 * a report that disagrees ends it, or the reader asks for another page. Each refused read keeps its own refusal,
 * so one read's answer does not end the other's wait: the line shown is of the refusal that arrived last among
 * those the page still holds, and a tick sends nothing while a busy service's `Retry-After` has not passed for
 * either read. A read still on its way is left to finish, since sending it again would end it, and a read slower
 * than a tick would then never be answered.
 *
 * A failure has the line of its read. The report's stays until a report is answered; the records' stays until rows
 * are shown or the walk ends. While the filter selected still needs its first page after a page that failed, the
 * retry for the same report waits for the next tick: a report that answers before that tick does not ask for the
 * page, and one that answers after it does, whenever it was sent. A next or previous page that failed leaves the
 * rows shown, and the reader asks again. A refused cursor does not wait: the report is read at once, unless
 * a busy service's `Retry-After` for the report has not passed, when the tick after it reads the report.
 *
 * The filter the reader selects and the filter of the rows shown are two values. They differ while the first page
 * of a new filter is on its way, and for as long as the service refuses it: the rows shown are then the filter
 * before, which a line says, and "previous" and "next" would walk that filter under the new one's name, so both are
 * disabled. A first page of the filter selected that failed is read again as any failed first page is, after the
 * next tick. The filter selected is kept while the report has no records to load, and the next that has is read
 * with it.
 */
@Component({
  selector: 'app-report',
  imports: [RouterLink, VerdictBadge, LastChecked, RawText],
  template: `
    <a routerLink="/" class="text-sm text-sky-700 underline">Overview</a>
    @if (waitNotice(); as notice) {
      <p role="status" class="mt-2 text-sm text-amber-800">{{ notice }}</p>
    }
    @if (detail(); as report) {
      @if (detailFailure(); as failure) {
        <p role="alert" class="mt-2 text-sm text-rose-700">{{ refreshFailed }} {{ failure }}</p>
      }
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
      @if (!isKnownKind(report.kind)) {
        <p class="mt-4 text-slate-500">
          This client does not recognize report kind “{{ report.kind }}”.
        </p>
      } @else if (report.kind === 'Text') {
        @if (streamTooLarge()) {
          <p class="mt-4 text-slate-500">{{ streamTooLargeLine }}</p>
        }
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
            [disabled]="!canLoadRecords()"
            (change)="applySeverityFilter($event)"
          >
            <option value="" [selected]="!selectedSeverity()">all</option>
            @for (option of severities; track option[0]) {
              <option [value]="option[0]" [selected]="selectedSeverity() === option[0]">
                {{ option[1] }}
              </option>
            }
          </select>
          @if (displayedPage()?.notice; as notice) {
            <span class="text-amber-800">{{ notice }}</span>
          }
          @if (hasFilterMismatch()) {
            <span class="text-amber-800">{{ filterMismatchNotice }}</span>
          }
        </div>
        @if (recordsFailure(); as failure) {
          <p role="alert" class="mt-4 text-rose-700">{{ failure }}</p>
        }
        @if (displayedPage(); as displayed) {
          @if (displayed.page.items.length === 0) {
            <p class="mt-4 text-slate-500">
              {{ getEmptyRecordsMessage(displayed, hasFilterMismatch()) }}
            </p>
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
                  @for (record of displayed.page.items; track record.recordId) {
                    <tr class="border-b border-slate-100 align-top">
                      <td class="p-2" [title]="record.code">
                        {{ severityLabel(record.severity) }}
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
              [disabled]="!pager.hasPrevious() || hasFilterMismatch()"
              (click)="loadPreviousPage()"
            >
              Previous
            </button>
            <span class="text-slate-500">page {{ pager.pageNumber() }}</span>
            <button
              type="button"
              class="rounded border border-slate-300 px-3 py-1 disabled:opacity-40"
              [disabled]="!displayed.page.hasMore || hasFilterMismatch()"
              (click)="loadNextPage(displayed.page)"
            >
              Next
            </button>
          </div>
        } @else if (!canLoadRecords()) {
          @if (recordsUnavailableMessage(); as line) {
            <p class="mt-4 text-slate-500">{{ line }}</p>
          }
        } @else if (isLoadingRecords()) {
          <p class="mt-4 text-slate-500">Loading records…</p>
        } @else if (!recordsFailure() && !waitNotice() && !isLoadingReport()) {
          <p class="mt-4 text-slate-500">{{ reloadOnRefresh }}</p>
        }
      }
    } @else if (detailFailure(); as failure) {
      <p role="alert" class="mt-4 text-rose-700">{{ failure }}</p>
    } @else if (!waitNotice()) {
      <p class="mt-4 text-slate-500">Loading…</p>
    }
  `,
})
export class ReportPage {
  readonly name = input.required<string>();

  private readonly api = inject(ReportsApi);
  protected readonly now = signal(Date.now());
  protected readonly severities = Object.entries(SEVERITIES);
  protected readonly isKnownKind = isKnownKind;
  protected readonly getEmptyRecordsMessage = getEmptyRecordsMessage;
  /** The latest report the service answered for this name. */
  protected readonly detail = signal<AtrReportDetail | undefined>(undefined);
  /** True while the records of the report shown can be loaded: the filter and the walk are offered then alone. */
  protected readonly canLoadRecords = computed(() => {
    const report = this.detail();
    return report !== undefined && isQueryableRecordsReport(report);
  });
  /** What the page says in place of records under a records report whose records cannot be loaded. */
  protected readonly recordsUnavailableMessage = computed(() => {
    const report = this.detail();
    return report === undefined ? undefined : getRecordsUnavailableMessage(report);
  });
  /** True for a text report with a stream past the service's bound, which keeps what output it has under the line. */
  protected readonly streamTooLarge = computed(() => {
    const report = this.detail();
    return report !== undefined && isStreamTooLarge(report);
  });
  /**
   * The rows shown, which agree with `detail`. Everything else the page holds of the records (the walk, their
   * failure, the read in flight or due again) is of the report shown too: `clearRecordsState` drops all of it at
   * once.
   */
  protected readonly displayedPage = signal<DisplayedRecordsPage | undefined>(undefined);
  /** The filter the reader selected, which the next first page is read with. */
  protected readonly selectedSeverity = signal<AtrRecordSeverity | undefined>(undefined);
  /** True while the rows shown are of another filter than the one selected. */
  protected readonly hasFilterMismatch = computed(() => {
    const displayed = this.displayedPage();
    return displayed !== undefined && displayed.severity !== this.selectedSeverity();
  });
  protected readonly filterMismatchNotice = OTHER_FILTER;
  protected readonly notCollected = NOT_COLLECTED;
  protected readonly outputUnavailable = OUTPUT_UNAVAILABLE;
  protected readonly streamTooLargeLine = STREAM_TOO_LARGE;
  protected readonly refreshFailed = REFRESH_FAILED;
  /** The walk over the records of the snapshot shown; a refused `snapshot` pin ends it as a refused cursor does. */
  protected readonly pager = new Pager([SNAPSHOT_FIELD]);
  /** The line of the last read of the report that failed, until a report is answered. */
  protected readonly detailFailure = signal<string | undefined>(undefined);
  /** The line of the last page read that failed, until rows are shown or the walk ends. */
  protected readonly recordsFailure = signal<string | undefined>(undefined);
  /**
   * True while a read of the report is on its way. Without rows its answer asks for the first page, so the page
   * does not say meanwhile that the records wait for the next refresh.
   */
  protected readonly isLoadingReport = signal(false);
  private readonly elapsed = inject(ELAPSED);
  /**
   * The refusal of a read of the report that the service refused for the moment, with a 429 or as busy, until
   * a read of the report is answered.
   */
  private readonly reportRefusal = signal<Refusal | undefined>(undefined);
  private readonly pendingPage = signal<PendingRecordsRequest | undefined>(undefined);
  /**
   * True while a page is on its way that no tick sent again. Without rows the page then says that records are
   * loading; while a read waits for the tick, the failure or the quota's line says why, or a line of its own does.
   */
  protected readonly isLoadingRecords = computed(() => {
    const pending = this.pendingPage();
    return pending !== undefined && pending.retryReason === undefined;
  });
  protected readonly reloadOnRefresh = RELOAD_ON_REFRESH;
  /** The refusal of the page of records that is due again, while it is refused. */
  private readonly pageRefusal = computed(() => {
    const pending = this.pendingPage();
    return pending?.retryReason === 'refused' ? pending.refusal : undefined;
  });
  /** The notice of the refusal that arrived last, of the report's and the page's. */
  protected readonly waitNotice = computed(() =>
    getLatestNotice(this.reportRefusal(), this.pageRefusal()),
  );
  /**
   * The snapshot of rows the page dropped and the reader did not leave, until a first page takes their place and
   * says so in its notice. While it is set no rows are shown, so the page that arrives is a first page.
   */
  private replacedSnapshotId: string | undefined;
  /**
   * True from a page read that failed until the next tick, or until a page is asked for or the walk ends. The
   * failed page is read again on a tick: a read of the report that was on its way when the page failed answers
   * before one, and would ask for the page again with what the service has just refused.
   */
  private isPageRetryDeferred = false;
  private reportSubscription?: Subscription;
  private recordsSubscription?: Subscription;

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
        // A busy service has not room for either read while its Retry-After has not passed for one of them.
        if (hasUnexpiredWait(this.elapsed(), this.reportRefusal(), this.pageRefusal())) {
          return;
        }
        this.isPageRetryDeferred = false;
        const pending = this.pendingPage();
        // One request for the tick. A page that is due again goes first, and alone: the service is limiting
        // requests, or a sign-out is ending them.
        if (pending?.retryReason) {
          if (!isRequestInFlight(this.recordsSubscription)) {
            // A refused read stays refused, under its line, until it is answered. One a sign-out ended goes as
            // a page asked for anew.
            this.loadRecordsPage(
              pending.request,
              pending.retryReason === 'refused' ? pending.refusal : undefined,
            );
          }
        } else {
          this.loadReportDetail();
        }
      });
    inject(DestroyRef).onDestroy(() => {
      this.reportSubscription?.unsubscribe();
      this.recordsSubscription?.unsubscribe();
    });
  }

  /** A severity as the filter's option names it; a token this client does not know is shown as it came. */
  protected severityLabel(severity: string): string {
    return ownValue(SEVERITIES, severity) ?? severity;
  }

  protected applySeverityFilter(event: Event): void {
    const select = event.target as HTMLSelectElement;
    const value = select.value;
    // The value is the element's, which a script or an extension can set to an option the page did not render. For
    // a value that is not a severity, the filter stays, no request is sent, and the element shows the filter again.
    // So it is for an element left without a selection, by a value none of its options has: its value then reads as
    // the empty string, which is the option "all".
    if (select.selectedIndex < 0 || (value !== '' && !isSeverity(value))) {
      select.value = this.selectedSeverity() ?? '';
      return;
    }
    const severity = value === '' ? undefined : value;
    this.selectedSeverity.set(severity);
    // Without records to load there is nothing to filter, and the element is disabled: a change it sends all the
    // same selects the filter for the next report that has them, and reads nothing.
    const report = this.detail();
    if (report && isQueryableRecordsReport(report)) {
      // The first page that follows is the reader's own, with nothing to say of rows it took the place of.
      this.replacedSnapshotId = undefined;
      this.loadRecordsPage({ snapshot: report.snapshotId, severity, position: this.pager.first() });
    }
  }

  protected loadNextPage(page: QueryAtrReportRecordsResult): void {
    if (page.nextCursor) {
      this.loadPageAt(this.pager.next(page.nextCursor));
    }
  }

  protected loadPreviousPage(): void {
    const position = this.pager.previous();
    if (position) {
      this.loadPageAt(position);
    }
  }

  /** Reads another page of the walk the rows shown belong to; while they are of another filter, there is none. */
  private loadPageAt(position: PagePosition): void {
    const report = this.detail();
    const displayed = this.displayedPage();
    if (report && isQueryableRecordsReport(report) && displayed && !this.hasFilterMismatch()) {
      this.loadRecordsPage({ snapshot: report.snapshotId, severity: displayed.severity, position });
    }
  }

  private open(): void {
    this.reportSubscription?.unsubscribe();
    this.detail.set(undefined);
    this.detailFailure.set(undefined);
    this.reportRefusal.set(undefined);
    this.clearRecordsState();
    this.replacedSnapshotId = undefined;
    this.selectedSeverity.set(undefined);
    this.loadReportDetail();
  }

  /** Reads the report's latest capture, unless a read of it is on its way. */
  private loadReportDetail(): void {
    if (isRequestInFlight(this.reportSubscription)) {
      return;
    }
    this.isLoadingReport.set(true);
    this.reportSubscription = this.api
      .report(this.name())
      // On an answer, a failure, and a request that is ended, by the page or by the interceptor.
      .pipe(finalize(() => this.isLoadingReport.set(false)))
      .subscribe({
        next: ({ report }) => this.showReport(report),
        error: (error: unknown) => this.failReport(error),
      });
  }

  /** Shows the report answered, and ends or starts the loading of its records as the report says. */
  private showReport(report: AtrReportDetail): void {
    this.now.set(Date.now());
    this.reportRefusal.set(undefined);
    // The answer is typed by a cast. One without a report, with the report of another name than the route's, or
    // without what the page decides by, is no answer to what the page asked, and what is shown stays.
    if (!hasRequiredReportFields(report, this.name())) {
      this.detailFailure.set(INVALID_ANSWER);
      return;
    }
    this.detailFailure.set(undefined);
    const shown = this.detail();
    this.detail.set(report);
    if (shown && !matchesReportState(shown, report)) {
      this.clearRecordsState();
    }
    if (!isQueryableRecordsReport(report)) {
      // A notice is of rows that took the place of rows, which a report without records has none of.
      this.replacedSnapshotId = undefined;
      return;
    }
    // The first page under the filter selected is needed while no rows are shown, and while the rows shown are of
    // the filter before, whose own first page failed. A pending read is that page, and is left to finish: asking
    // again would end it, and a first page slower than a tick would never arrive. A page that failed waits for the
    // tick.
    const needsFirstPage = !this.displayedPage() || this.hasFilterMismatch();
    if (needsFirstPage && !this.pendingPage() && !this.isPageRetryDeferred) {
      this.loadRecordsPage({
        snapshot: report.snapshotId,
        severity: this.selectedSeverity(),
        position: this.pager.first(),
      });
    }
  }

  private failReport(error: unknown): void {
    const refusal = toRefusal(error, this.elapsed());
    if (refusal !== undefined) {
      this.reportRefusal.set(refusal);
      return;
    }
    this.reportRefusal.set(undefined);
    const line =
      error instanceof ApiError && error.status === 404
        ? NO_SUCH_REPORT
        : getRequestErrorMessage(error);
    if (line) {
      this.detailFailure.set(line);
    }
  }

  /**
   * Reads one page of records, in place of the page read before it. `refusal` is set for a refused read a tick
   * sends again, which stays refused, under that refusal's notice, until it is answered.
   */
  private loadRecordsPage(request: RecordsPageRequest, refusal?: Refusal): void {
    const { cursor } = request.position;
    const retryReason = refusal === undefined ? undefined : 'refused';
    this.recordsSubscription?.unsubscribe();
    this.pendingPage.set({ request, retryReason, refusal });
    this.isPageRetryDeferred = false;
    let answered = false;
    this.recordsSubscription = this.api
      .records(this.name(), {
        limit: PAGE_SIZE,
        snapshot: request.snapshot,
        // A cursor carries the filter of the walk it belongs to.
        severity: cursor ? undefined : request.severity,
        cursor,
      })
      .subscribe({
        next: (page) => {
          answered = true;
          this.showPage(request, page);
        },
        error: (error: unknown) => {
          answered = true;
          this.failPage(request, error);
        },
        // A request that ends with neither is one the interceptor ended for a sign-out, which may yet be refused:
        // the read is due again, so a filter selected or a page asked for is not lost with it.
        complete: () => {
          if (!answered) {
            this.pendingPage.set({
              request,
              retryReason: retryReason ?? 'interrupted',
              refusal,
            });
          }
        },
      });
  }

  /** Shows a page that agrees with the report shown; one that does not is a failed read and leaves no rows. */
  private showPage(request: RecordsPageRequest, page: QueryAtrReportRecordsResult): void {
    this.pendingPage.set(undefined);
    // The answer is typed by a cast: without a summary to compare or a list of rows it is no answer.
    if (!page.report || !Array.isArray(page.items)) {
      this.isPageRetryDeferred = true;
      this.recordsFailure.set(INVALID_ANSWER);
      return;
    }
    const report = this.detail();
    if (!report || !matchesReportState(report, page.report)) {
      this.clearRecordsState();
      this.isPageRetryDeferred = true;
      this.recordsFailure.set(DISAGREEMENT);
      return;
    }
    const notice =
      this.replacedSnapshotId === undefined
        ? undefined
        : this.replacedSnapshotId === page.report.snapshotId
          ? SAME_CAPTURE
          : NEWER_CAPTURE;
    this.replacedSnapshotId = undefined;
    this.pager.show(request.position);
    this.displayedPage.set({ page, severity: request.severity, notice });
    this.recordsFailure.set(undefined);
  }

  private failPage(request: RecordsPageRequest, error: unknown): void {
    const refusal = toRefusal(error, this.elapsed());
    if (refusal !== undefined) {
      this.pendingPage.set({ request, retryReason: 'refused', refusal });
      return;
    }
    this.pendingPage.set(undefined);
    if (this.pager.restarts(error)) {
      this.clearRecordsState();
      if (request.position.cursor !== undefined) {
        // The walk has ended, and the report is read again at once for its first page. Not while a busy
        // service's wait for the report has not passed: the tick after it reads the report, as every tick does.
        if (!hasUnexpiredWait(this.elapsed(), this.reportRefusal())) {
          this.loadReportDetail();
        }
        return;
      }
      // A first page whose pin is refused: reading the report again at once would repeat without an end while the
      // service refuses, so the failure shows and the next tick reads again.
    }
    this.isPageRetryDeferred = true;
    const line = getRequestErrorMessage(error);
    if (line) {
      this.recordsFailure.set(line);
    }
  }

  /**
   * Drops what the page holds of the records: the rows, their failure, and the read in flight or due. The pager
   * keeps its place, which nothing reads without rows: the next page shown is a first page, and sets it.
   */
  private clearRecordsState(): void {
    this.recordsSubscription?.unsubscribe();
    this.pendingPage.set(undefined);
    this.recordsFailure.set(undefined);
    this.isPageRetryDeferred = false;
    const displayed = this.displayedPage();
    if (displayed) {
      this.replacedSnapshotId = displayed.page.report.snapshotId ?? undefined;
      this.displayedPage.set(undefined);
    }
  }
}

/** True for a token of the filter's options, read as an own property of their record. */
function isSeverity(value: string): value is AtrRecordSeverity {
  return ownValue(SEVERITIES, value) !== undefined;
}

/** True while a request has been sent and not yet answered. */
function isRequestInFlight(subscription: Subscription | undefined): boolean {
  return subscription !== undefined && !subscription.closed;
}

/**
 * True for an answer the page can show as the report of `expectedName`: what the page decides by has its type. The kind
 * and the verdict are tokens, known to this client or not; `stale` is a boolean; a snapshot, where there is one, is
 * an id of the service's form, since it becomes the pin of a request, and the request builder throws on a string it
 * cannot encode; counts, where there are any, are the four numbers the page compares and adds up. What the page only
 * shows (the times, the version, the output) is not checked here.
 */
function hasRequiredReportFields(report: unknown, expectedName: string): boolean {
  if (typeof report !== 'object' || report === null) {
    return false;
  }
  const {
    name: reportName,
    kind,
    verdict,
    stale,
    snapshotId,
    counts,
  } = report as Record<string, unknown>;
  return (
    reportName === expectedName &&
    isNonEmptyString(kind) &&
    isNonEmptyString(verdict) &&
    typeof stale === 'boolean' &&
    ((snapshotId ?? null) === null || isValidSnapshotId(snapshotId)) &&
    ((counts ?? null) === null || areSeverityCountsValid(counts))
  );
}

function isNonEmptyString(value: unknown): value is string {
  return typeof value === 'string' && value !== '';
}

function isValidSnapshotId(value: unknown): boolean {
  return typeof value === 'string' && SNAPSHOT_ID.test(value);
}

function areSeverityCountsValid(counts: unknown): boolean {
  return (
    typeof counts === 'object' &&
    counts !== null &&
    COUNT_NAMES.every((token) => {
      const count = (counts as Record<string, unknown>)[token];
      return typeof count === 'number' && Number.isInteger(count) && count >= 0;
    })
  );
}

/**
 * True for a report whose records the page can load: of kind `Records`, with a snapshot to pin a page to, a verdict
 * that states what the records say, and counts, which the service sets exactly where it has records. A text report
 * shares the three verdicts and has no counts.
 */
function isQueryableRecordsReport(report: AtrReportDetail): report is QueryableRecordsReport {
  return (
    report.kind === 'Records' &&
    !!report.snapshotId &&
    ownValue(VERDICTS_WITH_RECORDS, report.verdict) === true &&
    !!report.counts
  );
}

/**
 * True when two summaries state one capture in one state: every compared property agrees, an omitted one and a null
 * one alike. The service copies each of them from one reading of the capture, so a difference is two states of the
 * report, and the rows of one are not shown under the other.
 */
function matchesReportState(left: AtrReportSummary, right: AtrReportSummary): boolean {
  return (Object.keys(COMPARED_SUMMARY_FIELDS) as (keyof AtrReportSummary)[]).every(
    (key) =>
      !COMPARED_SUMMARY_FIELDS[key] ||
      (key === 'counts'
        ? severityCountsMatch(left.counts, right.counts)
        : (left[key] ?? null) === (right[key] ?? null)),
  );
}

function severityCountsMatch(
  left: AtrRecordSeverityCounts | null | undefined,
  right: AtrRecordSeverityCounts | null | undefined,
): boolean {
  return left && right
    ? COUNT_NAMES.every((token) => left[token] === right[token])
    : !left && !right;
}

/** True for a capture with a stream longer than the service reads. The answer does not say which stream. */
function isStreamTooLarge(report: AtrReportSummary): boolean {
  return report.verdict === 'Malformed' && report.snapshotErrorCode === 'stream-too-large';
}

/**
 * What the page says in place of records under a records report whose records cannot be loaded, by its verdict and
 * the code of its capture. Undefined for a verdict this client does not know: the badge says the token, and the
 * page does not say of it what it says of a verdict it knows.
 */
function getRecordsUnavailableMessage(report: AtrReportSummary): string | undefined {
  const lines: Record<AtrReportVerdict, string> = {
    // A verdict that has records, without the snapshot or the counts that come with them: the service sends none.
    Clean: RECORDS_UNAVAILABLE,
    Attention: RECORDS_UNAVAILABLE,
    Unreadable: RECORDS_UNAVAILABLE,
    UsageError: `The command reported a usage error. ${RECORDS_UNAVAILABLE}`,
    Failed:
      report.snapshotErrorCode === 'timed-out'
        ? `Collection timed out. ${RECORDS_UNAVAILABLE}`
        : `Collection failed. ${RECORDS_UNAVAILABLE}`,
    NotCollected: NOT_COLLECTED,
    Malformed: isStreamTooLarge(report)
      ? `${STREAM_TOO_LARGE} ${RECORDS_UNAVAILABLE}`
      : `The capture is malformed. ${RECORDS_UNAVAILABLE}`,
  };
  return ownValue(lines, report.verdict);
}

/**
 * What the page says under rows that are none. A report whose counts are all zero has no records under any filter;
 * otherwise an empty page under a filter says that the filter left none, since the service counts before it filters.
 * While another filter is selected, the line names the filter of the rows: "this filter" would read as the one the
 * selector shows.
 */
function getEmptyRecordsMessage(
  displayed: DisplayedRecordsPage,
  hasFilterMismatch: boolean,
): string {
  const counts = displayed.page.report.counts;
  if (displayed.severity === undefined || !counts || !COUNT_NAMES.some((token) => counts[token])) {
    return NO_RECORDS;
  }
  return hasFilterMismatch
    ? `No records match the ${SEVERITIES[displayed.severity]} filter.`
    : NO_MATCH;
}

/**
 * The line of a failed read. A 2xx that is no answer has the platform's line and not its own message, which names
 * a status that is not what failed. Status 0 and 5xx have none here: they open the error page through the
 * interceptor.
 */
function getRequestErrorMessage(error: unknown): string | undefined {
  if (isInvalidAnswer(error)) {
    return INVALID_ANSWER;
  }
  return error instanceof ApiError && error.status >= 400 && error.status < 500
    ? error.message
    : undefined;
}
