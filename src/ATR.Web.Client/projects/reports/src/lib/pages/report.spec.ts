import { provideHttpClient, withInterceptors } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, RouterOutlet, provideRouter, withComponentInputBinding } from '@angular/router';
import {
  ELAPSED,
  INVALID_ANSWER,
  REFRESH,
  REFRESH_FAILED,
  SERVICE_BUSY,
  SignOut,
  THROTTLED,
  errorInterceptor,
} from '@dagnodes/atr-web-platform';
import { Subject } from 'rxjs';
import { ReportPage } from './report';

const QUOTA = { responseStatus: { errorCode: 'QuotaExceeded', message: 'quota' } };
const TOO_MANY = { status: 429, statusText: 'Too Many Requests' };
const BUSY = { responseStatus: { errorCode: 'ServiceBusy', message: 'no place' } };
const UNAVAILABLE = {
  status: 503,
  statusText: 'Service Unavailable',
  headers: { 'Retry-After': '5' },
};
const FORBIDDEN = { responseStatus: { errorCode: 'Forbidden', message: 'refused by the service' } };
const GONE = { responseStatus: { errorCode: 'CursorExpired', message: 'expired' } };
const FIRST = '20261105T120000Z';
const NEWER = '20261105T121500Z';
const NOT_COLLECTED = 'This report has not been collected yet.';
const NO_SUCH_REPORT = 'No report has this name.';
const DISAGREEMENT =
  'The report and its records describe different states. The page will retry within a minute.';
const NEWER_CAPTURE = 'A newer capture is available. Showing its first page.';
const SAME_CAPTURE = 'Showing the first page of this capture again.';
const OTHER_FILTER = 'those of the filter before';
const RELOAD = 'Records will reload on the next refresh.';
const STREAM_TOO_LARGE = "A captured stream exceeds the service's size limit.";

type Report = Record<string, unknown>;
type RecordsVerdict = 'Attention' | 'Clean' | 'Unreadable';

/**
 * What the service states of a reading by its verdict: the exit that verdict comes from and counts that fold to it.
 * Each has more than one page of 50, and more than one page under the severity of its verdict: an attention report
 * has no unreadable row, since one would make it unreadable.
 */
const VERDICT_FACTS: Record<RecordsVerdict, { exitCode: number; counts: Record<string, number> }> =
  {
    Attention: { exitCode: 4, counts: { attention: 60, unreadable: 0, info: 0, ok: 20 } },
    Clean: { exitCode: 0, counts: { attention: 0, unreadable: 0, info: 20, ok: 60 } },
    Unreadable: { exitCode: 5, counts: { attention: 30, unreadable: 60, info: 0, ok: 0 } },
  };
/** The severity a row of an unfiltered page has, so a page's rows agree with its summary's verdict. */
const ROW_SEVERITY: Record<RecordsVerdict, string> = {
  Attention: 'Attention',
  Clean: 'Ok',
  Unreadable: 'Unreadable',
};

/** A records report with records to read: a snapshot, a verdict of a reading, its exit and its counts. */
function createRecordsReport(
  verdict: RecordsVerdict = 'Attention',
  snapshotId = FIRST,
  changes: Report = {},
): Report {
  return {
    name: 'layout',
    kind: 'Records',
    verdict,
    stale: false,
    snapshotId,
    collectedAt: '2026-11-05T12:00:04Z',
    atrVersion: 'ai-tools-admin 1.42.0',
    ...VERDICT_FACTS[verdict],
    ...changes,
  };
}

const ATTENTION = createRecordsReport();
const ATTENTION_COUNTS = VERDICT_FACTS.Attention.counts;
const CLEAN = createRecordsReport('Clean');
const NONE: Report = { name: 'layout', kind: 'Records', verdict: 'NotCollected', stale: false };
/** A records report of a capture without records: the properties of a capture, and no counts. */
function createUnavailableReport(verdict: string, changes: Report = {}): Report {
  return {
    name: 'layout',
    kind: 'Records',
    verdict,
    stale: false,
    snapshotId: FIRST,
    collectedAt: '2026-11-05T12:00:04Z',
    atrVersion: 'ai-tools-admin 1.42.0',
    exitCode: 1,
    ...changes,
  };
}
const TIMED_OUT = createUnavailableReport('Failed', {
  exitCode: 143,
  snapshotErrorCode: 'timed-out',
});
const MALFORMED = createUnavailableReport('Malformed', {
  exitCode: 0,
  snapshotErrorCode: 'stream-malformed',
});
const TEXT: Report = {
  name: 'layout',
  kind: 'Text',
  verdict: 'Clean',
  stale: false,
  snapshotId: FIRST,
  collectedAt: '2026-11-05T12:00:04Z',
  atrVersion: 'ai-tools-admin 1.42.0',
  exitCode: 0,
  text: 'kept output',
};

const answer = (report: Report) => ({ result: { report } });

/** The summary a page of records carries of `report`: the detail without what the detail alone has. */
function summary(report: Report): Report {
  const { command: _command, stderr: _stderr, text: _text, ...rest } = report;
  return rest;
}

/**
 * One page of `report`'s records, as the service would answer it: its summary, and rows of the severity asked for,
 * or of the report's verdict without a filter. A page with a next cursor is a full one of 50 rows, the first with
 * the id given, and the report has more than 50 records for it. The helper refuses rows of a severity the report's
 * counts do not have, so a filter that matches nothing is answered with no rows.
 *
 * Two simplifications. A page without a next cursor has the rows given, however many the counts leave for a last
 * page: the client does not count them. And the helper does not know which page of a walk it answers, so a walk
 * past its second page takes a report with the records for it.
 *
 * A page that disagrees with its report is a test's own, by `changes` to the summary.
 */
function page(
  report: Report,
  ids: string | string[],
  nextCursor?: string,
  changes: Report = {},
  filter?: string,
) {
  const severity = filter ?? ROW_SEVERITY[report['verdict'] as RecordsVerdict] ?? 'Attention';
  const rows =
    typeof ids !== 'string'
      ? ids
      : nextCursor
        ? Array.from({ length: 50 }, (_, row) => (row === 0 ? ids : `${ids}.${row + 1}`))
        : [ids];
  const counts = report['counts'] as Record<string, number> | null | undefined;
  if (counts && Object.keys(changes).length === 0) {
    const ofSeverity = counts[severity.toLowerCase()] ?? 0;
    const matching = filter
      ? ofSeverity
      : Object.values(counts).reduce((sum, count) => sum + count, 0);
    if (rows.length > ofSeverity) {
      throw new Error(`The report has ${ofSeverity} records of the severity ${severity}.`);
    }
    if (nextCursor !== undefined && (rows.length !== 50 || matching <= 50)) {
      throw new Error(`A page of ${rows.length} of ${matching} records has no page after it.`);
    }
  }
  return {
    result: {
      report: { ...summary(report), ...changes },
      items: rows.map((recordId) => ({
        recordId,
        severity,
        finding: 'mode-drift',
        subjectType: 'file',
        code: 'MSG-A7Z4',
        observedAt: '2026-11-05T12:00:04Z',
        item: [],
        subject: { text: '/opt/' + recordId },
        detail: 'drift',
      })),
      limit: 50,
      hasMore: nextCursor !== undefined,
      ...(nextCursor ? { nextCursor } : {}),
    },
  };
}

/** One page of `report`'s records under the filter `severity`: rows of that severity alone. */
function filteredPage(
  report: Report,
  severity: string,
  ids: string | string[],
  nextCursor?: string,
) {
  return page(report, ids, nextCursor, {}, severity);
}

/** A 400 that names one field of the request, as the service refuses a cursor or a pin. */
function refusedField(fieldName: string, message = 'x') {
  return {
    responseStatus: {
      errorCode: 'ValidationException',
      message,
      errors: [{ errorCode: 'Invalid', fieldName, message }],
    },
  };
}

const BAD_REQUEST = { status: 400, statusText: 'Bad Request' };

describe('ReportPage', () => {
  let backend: HttpTestingController;
  let ticks: Subject<void>;
  /** The page's elapsed clock, in milliseconds, which `later` moves; the wall clock is the test bed's. */
  let elapsed: number;
  const later = (seconds: number) => (elapsed += seconds * 1000);

  /**
   * Opens the page on `layout` and answers its first read of the report with `first`; without one, that read is the
   * test's to answer.
   */
  async function open(first?: Report) {
    ticks = new Subject<void>();
    elapsed = 0;
    // A test that fails can leave its module instantiated, and the tests after it would fail on configuring theirs.
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      imports: [ReportPage],
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: REFRESH, useValue: ticks },
        { provide: ELAPSED, useValue: () => elapsed },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(ReportPage);
    fixture.componentRef.setInput('name', 'layout');
    await fixture.whenStable();
    if (first) {
      backend.expectOne('/api/reports/layout').flush(answer(first));
      await fixture.whenStable();
    }
    return fixture;
  }

  /** Opens the page on `report` with its first page shown: the rows `ids`, and a next page where `nextCursor` is. */
  async function openWithRecords(
    report: Report,
    ids: string | string[] = 'r1',
    nextCursor?: string,
  ) {
    const fixture = await open(report);
    expectRecordsRequest().flush(page(report, ids, nextCursor));
    await fixture.whenStable();
    return fixture;
  }

  const isRecords = (request: { url: string }) => request.url === '/api/reports/layout/records';
  const expectReportRequest = () => backend.expectOne('/api/reports/layout');
  const expectRecordsRequest = () => backend.expectOne(isRecords);
  const expectNoRecordsRequest = () => backend.expectNone(isRecords);
  const expectNoReportRequest = () => backend.expectNone('/api/reports/layout');
  const cursorOf = (request: TestRequest) => request.request.params.get('cursor');
  const snapshotOf = (request: TestRequest) => request.request.params.get('snapshot');
  const severityOf = (request: TestRequest) => request.request.params.get('severity');
  const text = (element: HTMLElement) => element.textContent ?? '';
  const badge = (element: HTMLElement) =>
    element.querySelector('app-verdict-badge')?.textContent?.trim();
  const button = (element: HTMLElement, label: string) =>
    Array.from(element.querySelectorAll('button')).find((b) => b.textContent?.trim() === label)!;
  const select = (element: HTMLElement, value: string) => {
    const control = element.querySelector('select')!;
    control.value = value;
    control.dispatchEvent(new Event('change'));
  };

  afterEach(() => backend.verify());

  describe('the walk', () => {
    it('walks forward and back with the cursors of the pages it showed', async () => {
      const fixture = await open(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      const first = expectRecordsRequest();
      expect(cursorOf(first)).toBeNull();
      expect(snapshotOf(first)).toBe(FIRST);
      expect(first.request.params.get('limit')).toBe('50');
      first.flush(page(ATTENTION, 'r1', 'c1'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r1');
      expect(button(element, 'Previous').disabled).toBe(true);

      button(element, 'Next').click();
      const second = expectRecordsRequest();
      expect(cursorOf(second)).toBe('c1');
      expect(snapshotOf(second)).toBe(FIRST);
      second.flush(page(ATTENTION, 'r2'));
      await fixture.whenStable();
      expect(text(element)).toContain('page 2');
      expect(button(element, 'Next').disabled).toBe(true);

      button(element, 'Previous').click();
      const back = expectRecordsRequest();
      expect(cursorOf(back)).toBeNull();
      expect(snapshotOf(back)).toBe(FIRST);
      back.flush(page(ATTENTION, 'r1', 'c1'));
      await fixture.whenStable();
      expect(text(element)).toContain('page 1');
    });

    it('sends the severity filter on the first page and lets the cursor carry it after', async () => {
      const fixture = await openWithRecords(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;

      select(element, 'Attention');
      const filtered = expectRecordsRequest();
      expect(severityOf(filtered)).toBe('Attention');
      expect(snapshotOf(filtered)).toBe(FIRST);
      filtered.flush(filteredPage(ATTENTION, 'Attention', 'r5', 'c5'));
      await fixture.whenStable();
      const shownSeverities = Array.from(element.querySelectorAll('tbody tr td:first-child')).map(
        (cell) => cell.textContent?.trim(),
      );
      expect(shownSeverities).toHaveLength(50);
      expect(new Set(shownSeverities)).toEqual(new Set(['attention']));

      button(element, 'Next').click();
      const next = expectRecordsRequest();
      expect(next.request.params.keys().sort()).toEqual(['cursor', 'limit', 'snapshot']);
      expect(cursorOf(next)).toBe('c5');
      expect(snapshotOf(next)).toBe(FIRST);
      next.flush(filteredPage(ATTENTION, 'Attention', 'r6'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r6');
      expect(text(element)).toContain('page 2');
    });

    // The other filter tests select `Attention`, and those of a filter that matches nothing answer without looking
    // at the request: a page that sent one severity for every selection would pass them all.
    it.each(['Attention', 'Unreadable', 'Info', 'Ok'])(
      'sends the severity %s with the pin on the first page of its filter, and again when the tick sends a refused one',
      async (severity) => {
        const mixed = createRecordsReport('Unreadable', FIRST, {
          counts: { attention: 2, unreadable: 2, info: 2, ok: 2 },
        });
        const fixture = await openWithRecords(mixed);
        const element = fixture.nativeElement as HTMLElement;

        select(element, severity);
        const first = expectRecordsRequest();
        expect(severityOf(first)).toBe(severity);
        expect(snapshotOf(first)).toBe(FIRST);
        expect(cursorOf(first)).toBeNull();
        first.flush(QUOTA, TOO_MANY);
        await fixture.whenStable();

        ticks.next();
        const again = expectRecordsRequest();
        expect(severityOf(again)).toBe(severity);
        expect(snapshotOf(again)).toBe(FIRST);
        again.flush(filteredPage(mixed, severity, ['r5', 'r6']));
        await fixture.whenStable();
        const shownSeverities = Array.from(element.querySelectorAll('tbody tr td:first-child')).map(
          (cell) => cell.textContent?.trim(),
        );
        const label = severity.toLowerCase();
        expect(shownSeverities).toEqual([label, label]);
        expect(element.querySelector('select')!.value).toBe(severity);
      },
    );

    it('reads the report again on a refresh and keeps the walk on its snapshot', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      expectRecordsRequest().flush(page(ATTENTION, 'r2'));
      await fixture.whenStable();

      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      await fixture.whenStable();
      // backend.verify() in afterEach fails on a records request the refresh would have made.
      expect(text(element)).toContain('page 2');
      expect(text(element)).toContain('/opt/r2');
    });

    it('cancels the records request in flight when the route opens another report', async () => {
      const fixture = await open(ATTENTION);
      const pending = expectRecordsRequest();
      fixture.componentRef.setInput('name', 'assets');
      await fixture.whenStable();
      expect(pending.cancelled).toBe(true);
      backend.expectOne('/api/reports/assets').flush(answer({ ...NONE, name: 'assets' }));
      await fixture.whenStable();
      expect(text(fixture.nativeElement as HTMLElement)).toContain(NOT_COLLECTED);
    });

    it('ends the read of a report in flight when the route opens another, and reads the other', async () => {
      const fixture = await open();
      const pending = expectReportRequest();
      fixture.componentRef.setInput('name', 'assets');
      await fixture.whenStable();
      expect(pending.cancelled).toBe(true);
      backend.expectOne('/api/reports/assets').flush(answer({ ...NONE, name: 'assets' }));
      await fixture.whenStable();
      expect(text(fixture.nativeElement as HTMLElement)).toContain(NOT_COLLECTED);
    });

    it('ends both reads in flight when the page is left', async () => {
      const fixture = await open(ATTENTION);
      const page = expectRecordsRequest();
      ticks.next();
      const report = expectReportRequest();
      fixture.destroy();
      expect(page.cancelled).toBe(true);
      expect(report.cancelled).toBe(true);
    });

    it('leaves what it held of one report when the route opens another', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      select(element, 'Attention');
      expectRecordsRequest().flush(FORBIDDEN, { status: 403, statusText: 'Forbidden' });
      await fixture.whenStable();
      expect(text(element)).toContain('refused by the service');

      fixture.componentRef.setInput('name', 'assets');
      await fixture.whenStable();
      expect(text(element)).not.toContain('refused by the service');
      expect(text(element)).not.toContain('/opt/r1');
      // The report shown was the other name's: it goes before the answer for this one arrives.
      expect(badge(element)).toBeUndefined();
      expect(text(element)).toContain('Loading…');
      backend
        .expectOne('/api/reports/assets')
        .flush(answer({ ...createRecordsReport('Clean', NEWER), name: 'assets' }));
      // The first page of the other report is its own: unfiltered, and with no notice of rows it took the place of.
      const first = backend.expectOne((request) => request.url === '/api/reports/assets/records');
      expect(severityOf(first)).toBeNull();
      expect(snapshotOf(first)).toBe(NEWER);
      first.flush(page({ ...createRecordsReport('Clean', NEWER), name: 'assets' }, 'a1'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/a1');
      expect(text(element)).not.toContain(NEWER_CAPTURE);
      expect(text(element)).not.toContain(OTHER_FILTER);
    });

    it('offers every severity once, after all, in the order of their weight', async () => {
      const fixture = await openWithRecords(ATTENTION);
      const options = Array.from(
        (fixture.nativeElement as HTMLElement).querySelectorAll('select option'),
      ) as HTMLOptionElement[];
      expect(options.map((option) => option.value)).toEqual([
        '',
        'Attention',
        'Unreadable',
        'Info',
        'Ok',
      ]);
      expect(options.map((option) => option.textContent?.trim())).toEqual([
        'all',
        'attention',
        'unreadable',
        'info',
        'ok',
      ]);
    });

    // An option the page did not render, as a script or an extension can add one: a token that is no severity, and
    // names that every object inherits.
    it.each(['critical', 'constructor', '__proto__', 'toString'])(
      'sends nothing and keeps the filter selected when the selector is changed to %s',
      async (value) => {
        const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;
        const control = element.querySelector('select')!;
        select(element, 'Attention');
        expectRecordsRequest().flush(filteredPage(ATTENTION, 'Attention', 'r5', 'c5'));
        await fixture.whenStable();

        control.add(new Option(value, value));
        control.value = value;
        expect(control.value).toBe(value);
        control.dispatchEvent(new Event('change'));
        await fixture.whenStable();
        // backend.verify() in afterEach fails on a records request this change would send.
        expect(control.value).toBe('Attention');
        expect(text(element)).toContain('/opt/r5');
        expect(text(element)).not.toContain(OTHER_FILTER);
        expect(button(element, 'Next').disabled).toBe(false);

        button(element, 'Next').click();
        const next = expectRecordsRequest();
        expect(cursorOf(next)).toBe('c5');
        next.flush(filteredPage(ATTENTION, 'Attention', 'r6'));
      },
    );

    // A value that none of the element's options has leaves the element without a selection, and its value reads as
    // the empty string, which is the option "all".
    it('sends nothing and keeps the filter selected when the selector is left without a selection', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      const control = element.querySelector('select')!;
      select(element, 'Attention');
      expectRecordsRequest().flush(filteredPage(ATTENTION, 'Attention', 'r5', 'c5'));
      await fixture.whenStable();

      control.value = 'critical';
      expect(control.selectedIndex).toBe(-1);
      expect(control.value).toBe('');
      control.dispatchEvent(new Event('change'));
      await fixture.whenStable();
      // backend.verify() in afterEach fails on the unfiltered request this change would send.
      expect(control.value).toBe('Attention');
      expect(text(element)).toContain('/opt/r5');
      expect(text(element)).not.toContain(OTHER_FILTER);

      control.selectedIndex = 0;
      control.dispatchEvent(new Event('change'));
      const all = expectRecordsRequest();
      expect(severityOf(all)).toBeNull();
      all.flush(page(ATTENTION, 'r1', 'c1'));
    });

    it('disables the walk while the first page of a newly selected filter is on its way', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      expect(button(element, 'Next').disabled).toBe(false);

      select(element, 'Attention');
      await fixture.whenStable();
      // The page shown is still the unfiltered one, whose cursor would walk it under the new filter's name, and
      // a line says whose records they are for as long as the new filter's page is on its way.
      expect(button(element, 'Next').disabled).toBe(true);
      expect(text(element)).toContain('/opt/r1');
      expect(text(element)).toContain(OTHER_FILTER);

      expectRecordsRequest().flush(filteredPage(ATTENTION, 'Attention', 'r5', 'c5'));
      await fixture.whenStable();
      expect(button(element, 'Next').disabled).toBe(false);
      expect(text(element)).not.toContain(OTHER_FILTER);
    });

    it('sends no page with the cursor of rows of another filter, forward or back', async () => {
      // A second page with a page after it: more than 100 records.
      const long = createRecordsReport('Attention', FIRST, {
        counts: { attention: 101, unreadable: 0, info: 0, ok: 0 },
      });
      const fixture = await openWithRecords(long, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      expectRecordsRequest().flush(page(long, 'r2', 'c2'));
      await fixture.whenStable();

      select(element, 'Attention');
      const filtered = expectRecordsRequest();
      await fixture.whenStable();
      expect(button(element, 'Previous').disabled).toBe(true);
      expect(button(element, 'Next').disabled).toBe(true);
      // The buttons are disabled; a click a script sends all the same reads nothing and leaves the filter's page.
      button(element, 'Next').dispatchEvent(new Event('click'));
      button(element, 'Previous').dispatchEvent(new Event('click'));
      expectNoRecordsRequest();
      expect(filtered.cancelled).toBe(false);
      filtered.flush(filteredPage(long, 'Attention', 'r5'));
    });
  });

  describe('the report shown is the latest one answered', () => {
    it.each<[RecordsVerdict, RecordsVerdict]>([
      ['Attention', 'Clean'],
      ['Clean', 'Attention'],
    ])(
      'drops the rows of a capture read as %s when a refresh reads the same capture as %s, and asks for its first page',
      async (before, after) => {
        const fixture = await openWithRecords(createRecordsReport(before), 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;
        button(element, 'Next').click();
        expectRecordsRequest().flush(page(createRecordsReport(before), 'r2'));
        await fixture.whenStable();

        ticks.next();
        expectReportRequest().flush(answer(createRecordsReport(after)));
        await fixture.whenStable();
        expect(badge(element)).toBe(after === 'Clean' ? 'Clean' : 'Needs attention');
        expect(text(element)).not.toContain('/opt/');
        expect(text(element)).toContain('Loading records…');

        const first = expectRecordsRequest();
        expect(cursorOf(first)).toBeNull();
        expect(snapshotOf(first)).toBe(FIRST);
        first.flush(page(createRecordsReport(after), 'r9'));
        await fixture.whenStable();
        expect(text(element)).toContain('/opt/r9');
        expect(text(element)).toContain('page 1');
        expect(text(element)).toContain(SAME_CAPTURE);
      },
    );

    it('keeps the rows and the walk when a refresh changes stale alone, and shows the mark', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      expectRecordsRequest().flush(page(ATTENTION, 'r2'));
      await fixture.whenStable();
      expect(text(element)).not.toContain('(stale)');

      ticks.next();
      expectReportRequest().flush(answer({ ...ATTENTION, stale: true }));
      await fixture.whenStable();
      // backend.verify() in afterEach fails on a first page the refresh would have asked for.
      expect(text(element)).toContain('(stale)');
      expect(text(element)).toContain('page 2');
      expect(text(element)).toContain('/opt/r2');
    });

    it('shows a page asked before a refresh under the report the refresh answered', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      const next = expectRecordsRequest();

      ticks.next();
      expectReportRequest().flush(answer({ ...ATTENTION, stale: true }));
      await fixture.whenStable();
      expect(next.cancelled).toBe(false);
      // The page carries the summary of its own reading, which was not stale: it does not take the mark away.
      next.flush(page(ATTENTION, 'r2'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r2');
      expect(text(element)).toContain('page 2');
      expect(text(element)).toContain('(stale)');
    });

    it('ends a page asked before a refresh that answers another state of the report, and never shows it', async () => {
      const fixture = await openWithRecords(CLEAN, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      const next = expectRecordsRequest();

      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      await fixture.whenStable();
      expect(next.cancelled).toBe(true);
      expect(badge(element)).toBe('Needs attention');
      expect(text(element)).not.toContain('/opt/r1');

      const first = expectRecordsRequest();
      expect(cursorOf(first)).toBeNull();
      first.flush(page(ATTENTION, 'r9'));
      await fixture.whenStable();
      expect(badge(element)).toBe('Needs attention');
      expect(text(element)).toContain('/opt/r9');
      expect(text(element)).toContain('page 1');
    });

    it('shows a newer capture at once, without the rows of the one before, and its first page under a notice', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      expectRecordsRequest().flush(page(ATTENTION, 'r2'));
      await fixture.whenStable();

      ticks.next();
      expectReportRequest().flush(answer(createRecordsReport('Clean', NEWER)));
      await fixture.whenStable();
      expect(badge(element)).toBe('Clean');
      expect(text(element)).not.toContain('/opt/');
      expect(text(element)).not.toContain('page 2');
      expect(text(element)).toContain('Loading records…');
      expect(text(element)).not.toContain(NEWER_CAPTURE);

      const first = expectRecordsRequest();
      expect(snapshotOf(first)).toBe(NEWER);
      expect(cursorOf(first)).toBeNull();
      first.flush(page(createRecordsReport('Clean', NEWER), 'r9', 'c9'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r9');
      expect(text(element)).toContain('page 1');
      expect(text(element)).toContain(NEWER_CAPTURE);
      expect(badge(element)).toBe('Clean');

      // The notice is of the first page: the next move ends it.
      button(element, 'Next').click();
      expectRecordsRequest().flush(page(createRecordsReport('Clean', NEWER), 'r10'));
      await fixture.whenStable();
      expect(text(element)).toContain('page 2');
      expect(text(element)).not.toContain(NEWER_CAPTURE);
    });

    it('reads the newer capture when the filter changes before its first page arrives', async () => {
      const fixture = await openWithRecords(CLEAN, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      ticks.next();
      expectReportRequest().flush(answer(createRecordsReport('Attention', NEWER)));
      await fixture.whenStable();
      const first = expectRecordsRequest();

      select(element, 'Attention');
      expect(first.cancelled).toBe(true);
      const filtered = expectRecordsRequest();
      expect(snapshotOf(filtered)).toBe(NEWER);
      expect(severityOf(filtered)).toBe('Attention');
      expect(cursorOf(filtered)).toBeNull();
      filtered.flush(page(createRecordsReport('Attention', NEWER), 'r9'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r9');
      // The first page is the one the reader asked for, and says nothing of rows it took the place of.
      expect(text(element)).not.toContain(NEWER_CAPTURE);
    });

    it('keeps the filter selected across captures', async () => {
      const fixture = await openWithRecords(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      select(element, 'Attention');
      expectRecordsRequest().flush(filteredPage(ATTENTION, 'Attention', 'r5'));
      await fixture.whenStable();

      ticks.next();
      expectReportRequest().flush(answer(createRecordsReport('Attention', NEWER)));
      const first = expectRecordsRequest();
      expect(snapshotOf(first)).toBe(NEWER);
      expect(severityOf(first)).toBe('Attention');
      first.flush(page(createRecordsReport('Attention', NEWER), 'r9'));
      await fixture.whenStable();
      expect(element.querySelector('select')!.value).toBe('Attention');
      expect(text(element)).toContain(NEWER_CAPTURE);
    });

    it('shows the badge of a newer capture over the quota line when its first page is refused with a 429, and sends that page on the tick', async () => {
      const fixture = await openWithRecords(CLEAN);
      const element = fixture.nativeElement as HTMLElement;

      ticks.next();
      expectReportRequest().flush(answer(createRecordsReport('Attention', NEWER)));
      expectRecordsRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      expect(badge(element)).toBe('Needs attention');
      expect(text(element)).toContain(THROTTLED);
      expect(text(element)).not.toContain('/opt/');
      expect(text(element)).not.toContain('Loading');

      ticks.next();
      expectNoReportRequest();
      const again = expectRecordsRequest();
      expect(snapshotOf(again)).toBe(NEWER);
      expect(cursorOf(again)).toBeNull();
      again.flush(page(createRecordsReport('Attention', NEWER), 'r9'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(THROTTLED);
      expect(text(element)).toContain('/opt/r9');
      expect(text(element)).toContain(NEWER_CAPTURE);
    });

    it('leaves a first page that is slower than a tick to finish', async () => {
      const fixture = await open(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      const first = expectRecordsRequest();

      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      await fixture.whenStable();
      expectNoRecordsRequest();
      expect(first.cancelled).toBe(false);
      first.flush(page(ATTENTION, 'r1'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r1');
    });

    it('says that records are loading while a first page is on its way, under a refused refresh too', async () => {
      const fixture = await open(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      const first = expectRecordsRequest();
      expect(text(element)).toContain('Loading records…');

      ticks.next();
      expectReportRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      expect(text(element)).toContain(THROTTLED);
      expect(text(element)).toContain('Loading records…');
      first.flush(page(ATTENTION, 'r1'));
      await fixture.whenStable();
      expect(text(element)).not.toContain('Loading');
    });

    it('sends one read of the report at a time', async () => {
      const fixture = await open();
      const first = expectReportRequest();
      ticks.next();
      expectNoReportRequest();
      expect(first.cancelled).toBe(false);
      first.flush(answer(NONE));
      await fixture.whenStable();
    });

    // Each report is no reading. The records read is a "next" that an overlapping read of the report overtakes: in
    // flight, or refused with a 429 and due again. A tick with a page due again sends that page alone, so the read
    // of the report is on its way before the 429 arrives.
    describe.each<[string, Report, string]>([
      ['a collection that timed out', TIMED_OUT, 'Failed'],
      ['a malformed capture', MALFORMED, 'Malformed'],
      ['no capture', NONE, 'Not collected'],
      [
        'a verdict the client does not know',
        createUnavailableReport('degraded'),
        'Unknown verdict: degraded',
      ],
      ['a kind the client does not know', { ...CLEAN, kind: 'matrix' }, 'Clean'],
      ['a text report', TEXT, 'Clean'],
    ])('a refresh that answers %s', (_name, target, label) => {
      it.each(['in flight', 'due again'])(
        'ends a page read that is %s, shows the report at once and reads no records',
        async (state) => {
          const fixture = await openWithRecords(CLEAN, 'r1', 'c1');
          const element = fixture.nativeElement as HTMLElement;
          ticks.next();
          const refresh = expectReportRequest();
          button(element, 'Next').click();
          const next = expectRecordsRequest();
          if (state === 'due again') {
            next.flush(QUOTA, TOO_MANY);
            await fixture.whenStable();
            expect(text(element)).toContain(THROTTLED);
          }

          refresh.flush(answer(target));
          await fixture.whenStable();
          if (state === 'in flight') {
            expect(next.cancelled).toBe(true);
          }
          expect(badge(element)).toBe(label);
          expect(text(element)).not.toContain('/opt/');
          expect(text(element)).not.toContain(THROTTLED);
          expect(text(element)).not.toContain('Loading');
          expect(text(element)).not.toContain('No records');

          // The tick reads the report, and not the page of a state the report no longer has.
          ticks.next();
          expectNoRecordsRequest();
          expectReportRequest().flush(answer(target));
          await fixture.whenStable();
          expectNoRecordsRequest();
          expect(text(element)).not.toContain('/opt/');
        },
      );

      it('reads the first page of a reading that follows, under the same snapshot too', async () => {
        const fixture = await openWithRecords(CLEAN);
        const element = fixture.nativeElement as HTMLElement;
        ticks.next();
        expectReportRequest().flush(answer(target));
        await fixture.whenStable();
        expectNoRecordsRequest();

        ticks.next();
        expectReportRequest().flush(answer(CLEAN));
        const first = expectRecordsRequest();
        expect(snapshotOf(first)).toBe(FIRST);
        expect(cursorOf(first)).toBeNull();
        first.flush(page(CLEAN, 'r9'));
        await fixture.whenStable();
        expect(badge(element)).toBe('Clean');
        expect(text(element)).toContain('/opt/r9');
        // No rows stood in between for these to take the place of.
        expect(text(element)).not.toContain(SAME_CAPTURE);
        expect(text(element)).not.toContain(NEWER_CAPTURE);
      });
    });

    it.each<[string, Report]>([
      ['a collection that timed out', TIMED_OUT],
      ['a malformed capture', MALFORMED],
      ['no capture', NONE],
      ['a verdict the client does not know', createUnavailableReport('degraded')],
      ['a reading without counts', { ...CLEAN, counts: null }],
    ])(
      'disables the selector under %s, and a change it sends all the same reads nothing',
      async (_name, target) => {
        const fixture = await open(target);
        const element = fixture.nativeElement as HTMLElement;
        const control = element.querySelector('select')!;
        expect(control.disabled).toBe(true);
        expect(element.querySelector('button')).toBeNull();

        select(element, 'Attention');
        await fixture.whenStable();
        expectNoRecordsRequest();
      },
    );

    // The service sends counts with the three verdicts of a reading alone. A report that carries them under
    // another verdict is still no reading: its verdict says that the records are not there to read.
    it.each(['UsageError', 'Failed', 'NotCollected', 'Malformed'])(
      'reads no records of a report whose verdict is %s, whatever counts it carries',
      async (verdict) => {
        const fixture = await open(createRecordsReport('Clean', FIRST, { verdict }));
        const element = fixture.nativeElement as HTMLElement;
        // backend.verify() in afterEach fails on a records request.
        expect(element.querySelector('select')!.disabled).toBe(true);
        expect(text(element)).not.toContain('Loading');
      },
    );

    it('waits for the first capture of the report before it reads records, and reads that capture with the filter', async () => {
      const fixture = await open(NONE);
      const element = fixture.nativeElement as HTMLElement;
      const control = element.querySelector('select')!;
      expect(control.disabled).toBe(true);
      expect(text(element)).toContain(NOT_COLLECTED);

      // A change the disabled control would not send, as a script could: it selects the filter of the next reading.
      select(element, 'Attention');
      await fixture.whenStable();
      expectNoRecordsRequest();

      // The first capture is published between the report read and the next tick.
      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      const first = expectRecordsRequest();
      expect(snapshotOf(first)).toBe(FIRST);
      expect(severityOf(first)).toBe('Attention');
      first.flush(page(ATTENTION, 'r1'));
      await fixture.whenStable();
      expect(control.disabled).toBe(false);
      expect(text(element)).toContain('/opt/r1');
      expect(text(element)).not.toContain(NOT_COLLECTED);
    });

    it('takes a report of another name than the route for no answer', async () => {
      const fixture = await openWithRecords(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      ticks.next();
      expectReportRequest().flush(
        answer({ ...createRecordsReport('Clean', NEWER), name: 'assets' }),
      );
      await fixture.whenStable();
      // backend.verify() in afterEach fails on a first page of the other report.
      expect(text(element)).toContain(`${REFRESH_FAILED} ${INVALID_ANSWER}`);
      expect(badge(element)).toBe('Needs attention');
      expect(text(element)).toContain('/opt/r1');
    });

    // The answer is typed by a cast. What the page decides by is checked before the answer takes the place of
    // a report shown: its kind, its verdict and `stale`, the snapshot a page is pinned to, and the counts.
    it.each<[string, Report]>([
      ['nothing but its name', { name: 'layout' }],
      ['no kind', { ...ATTENTION, kind: undefined }],
      ['an empty kind', { ...ATTENTION, kind: '' }],
      ['a kind that is no string', { ...ATTENTION, kind: 7 }],
      ['no verdict', { ...ATTENTION, verdict: undefined }],
      ['an empty verdict', { ...ATTENTION, verdict: '' }],
      ['a verdict that is no string', { ...ATTENTION, verdict: ['Clean'] }],
      ['no stale', { ...ATTENTION, stale: undefined }],
      ['a stale that is no boolean', { ...ATTENTION, stale: 'false' }],
      ['a snapshot that is a list', { ...ATTENTION, snapshotId: [] }],
      ['an empty snapshot', { ...ATTENTION, snapshotId: '' }],
      ['a snapshot that is a number', { ...ATTENTION, snapshotId: 20261105 }],
      ['counts without their members', { ...ATTENTION, counts: {} }],
      ['counts that are a list', { ...ATTENTION, counts: [] }],
      ['a count that is a string', { ...ATTENTION, counts: { ...ATTENTION_COUNTS, ok: '2' } }],
      ['a count below zero', { ...ATTENTION, counts: { ...ATTENTION_COUNTS, info: -1 } }],
      [
        'a count that is no integer',
        { ...ATTENTION, counts: { ...ATTENTION_COUNTS, attention: 1.5 } },
      ],
      [
        'a count that is missing',
        { ...ATTENTION, counts: { attention: 60, unreadable: 0, info: 0 } },
      ],
    ])('takes a report with %s for no answer, and keeps what is shown', async (_name, broken) => {
      const fixture = await openWithRecords(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      ticks.next();
      expectReportRequest().flush(answer(broken));
      await fixture.whenStable();
      // backend.verify() in afterEach fails on a records request the answer would have started.
      expect(text(element)).toContain(`${REFRESH_FAILED} ${INVALID_ANSWER}`);
      expect(badge(element)).toBe('Needs attention');
      expect(text(element)).toContain('/opt/r1');
      expect(element.querySelector('select')!.disabled).toBe(false);
    });

    // A snapshot becomes the pin of a records request. One that is not an id of the service's form is not sent:
    // the request builder throws on a string it cannot encode, before a request exists to wait for.
    it.each<[string, string]>([
      ['an unpaired surrogate', '\ud800'],
      ['white space alone', '   '],
      ['an id and a line feed', FIRST + '\n'],
      ['an id with a letter in its date', '2026110XT120000Z'],
      ['an id and more', FIRST + '0'],
      ['an id after more', '0' + FIRST],
    ])(
      'takes a report whose snapshot is %s for no answer, and reads the next valid one',
      async (_name, snapshotId) => {
        const fixture = await openWithRecords(ATTENTION);
        const element = fixture.nativeElement as HTMLElement;
        ticks.next();
        expectReportRequest().flush(answer(createRecordsReport('Clean', snapshotId)));
        await fixture.whenStable();
        expectNoRecordsRequest();
        expect(text(element)).toContain(`${REFRESH_FAILED} ${INVALID_ANSWER}`);
        expect(badge(element)).toBe('Needs attention');
        expect(text(element)).toContain('/opt/r1');
        expect(text(element)).not.toContain('Loading');

        ticks.next();
        expectReportRequest().flush(answer(createRecordsReport('Clean', NEWER)));
        const first = expectRecordsRequest();
        expect(snapshotOf(first)).toBe(NEWER);
        first.flush(page(createRecordsReport('Clean', NEWER), 'r9'));
        await fixture.whenStable();
        expect(badge(element)).toBe('Clean');
        expect(text(element)).toContain('/opt/r9');
        expect(text(element)).not.toContain(INVALID_ANSWER);
      },
    );

    it('takes a report with nothing but its name for no answer on the first read', async () => {
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      expectReportRequest().flush(answer({ name: 'layout' }));
      await fixture.whenStable();
      expect(text(element)).toContain(INVALID_ANSWER);
      expect(element.querySelector('app-verdict-badge')).toBeNull();
      expect(text(element)).not.toContain('Loading');
    });

    it('takes an answer without a report for no answer', async () => {
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      expectReportRequest().flush({ result: {} });
      await fixture.whenStable();
      expect(text(element)).toContain(INVALID_ANSWER);
      expect(text(element)).not.toContain('Loading');
    });
  });

  describe('a page is compared when it arrives', () => {
    // Each change is one property of the page's summary, the report's being as `ATTENTION` has it.
    it.each<[string, Report]>([
      ['name', { name: 'assets' }],
      ['kind', { kind: 'Text' }],
      ['snapshotId', { snapshotId: NEWER }],
      ['collectedAt', { collectedAt: '2026-11-05T12:00:05Z' }],
      ['collectedAt, omitted', { collectedAt: undefined }],
      ['atrVersion', { atrVersion: 'ai-tools-admin 1.43.0' }],
      ['atrVersion, null', { atrVersion: null }],
      ['exitCode', { exitCode: 5 }],
      ['exitCode, null', { exitCode: null }],
      ['verdict', { verdict: 'Unreadable' }],
      ['snapshotErrorCode', { snapshotErrorCode: 'exit-fold-mismatch' }],
      ['counts, omitted', { counts: undefined }],
      ['counts.attention', { counts: { ...ATTENTION_COUNTS, attention: 61 } }],
      ['counts.unreadable', { counts: { ...ATTENTION_COUNTS, unreadable: 1 } }],
      ['counts.info', { counts: { ...ATTENTION_COUNTS, info: 1 } }],
      ['counts.ok', { counts: { ...ATTENTION_COUNTS, ok: 21 } }],
    ])('shows no rows of a page whose summary differs in %s', async (_name, changes) => {
      const fixture = await open(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      expectRecordsRequest().flush(page(ATTENTION, 'r1', 'c1', changes));
      await fixture.whenStable();
      expect(text(element)).toContain(DISAGREEMENT);
      expect(text(element)).not.toContain('/opt/r1');
      expect(text(element)).not.toContain('Loading');
      expect(element.querySelector('button')).toBeNull();
      expect(badge(element)).toBe('Needs attention');
    });

    it('shows no rows of a malformed summary without items, and does not say that there are no records', async () => {
      const fixture = await open(CLEAN);
      const element = fixture.nativeElement as HTMLElement;
      expectRecordsRequest().flush(page(CLEAN, [], undefined, summary(MALFORMED)));
      await fixture.whenStable();
      expect(text(element)).toContain(DISAGREEMENT);
      expect(text(element)).not.toContain('No records');
      expect(badge(element)).toBe('Clean');
    });

    it.each<[string, Report, Report]>([
      ['stale alone', {}, { stale: true }],
      ['a property one omits and the other has as null', { snapshotErrorCode: null }, {}],
      ['a property one has as null and the other omits', {}, { snapshotErrorCode: null }],
    ])('shows a page whose summary differs in %s', async (_name, ofReport, ofPage) => {
      const fixture = await open({ ...ATTENTION, ...ofReport });
      const element = fixture.nativeElement as HTMLElement;
      expectRecordsRequest().flush(page(ATTENTION, 'r1', undefined, ofPage));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r1');
      expect(text(element)).not.toContain(DISAGREEMENT);
      // The mark is the report's, which the page does not set.
      expect(text(element)).not.toContain('(stale)');
    });

    it('drops the rows shown and does not move the pager when a later page disagrees, and reads the report and its first page on the tick', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      expectRecordsRequest().flush(page(ATTENTION, 'r2', undefined, { verdict: 'Clean' }));
      await fixture.whenStable();
      expect(text(element)).toContain(DISAGREEMENT);
      expect(text(element)).not.toContain('/opt/');
      expect(text(element)).not.toContain('page 2');
      expect(badge(element)).toBe('Needs attention');
      expectNoReportRequest();
      expectNoRecordsRequest();

      // One request of each a tick: the report, and the first page its answer asks for.
      ticks.next();
      expectNoRecordsRequest();
      expectReportRequest().flush(answer(ATTENTION));
      const first = expectRecordsRequest();
      expect(cursorOf(first)).toBeNull();
      await fixture.whenStable();
      // The failure is the records', and stays until rows are shown.
      expect(text(element)).toContain(DISAGREEMENT);
      first.flush(page(ATTENTION, 'r1', 'c1'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(DISAGREEMENT);
      expect(text(element)).toContain('/opt/r1');
      expect(text(element)).toContain('page 1');
      expect(text(element)).toContain(SAME_CAPTURE);
    });

    it('does not ask again for a page that disagreed when a refresh answers before the tick', async () => {
      const fixture = await open(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      const first = expectRecordsRequest();
      ticks.next();
      const refresh = expectReportRequest();
      first.flush(page(ATTENTION, 'r1', undefined, { verdict: 'Clean' }));
      await fixture.whenStable();
      expect(text(element)).toContain(DISAGREEMENT);

      refresh.flush(answer(ATTENTION));
      await fixture.whenStable();
      expectNoRecordsRequest();
      expect(text(element)).toContain(DISAGREEMENT);

      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      expectRecordsRequest().flush(page(ATTENTION, 'r1'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r1');
      expect(text(element)).not.toContain(DISAGREEMENT);
    });

    it('does not ask again for a page that was no answer when a refresh answers before the tick', async () => {
      const fixture = await open(ATTENTION);
      const first = expectRecordsRequest();
      ticks.next();
      const refresh = expectReportRequest();
      first.flush({ result: { items: [], limit: 50, hasMore: false } });
      await fixture.whenStable();

      refresh.flush(answer(ATTENTION));
      await fixture.whenStable();
      expectNoRecordsRequest();

      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      expectRecordsRequest().flush(page(ATTENTION, 'r1'));
    });

    it('takes a page without a summary for no answer, and keeps the rows shown', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      expectRecordsRequest().flush({ result: { items: [], limit: 50, hasMore: false } });
      await fixture.whenStable();
      expect(text(element)).toContain(INVALID_ANSWER);
      expect(text(element)).toContain('/opt/r1');
      expect(text(element)).toContain('page 1');
    });

    it('takes a page without a list of rows for no answer', async () => {
      const fixture = await open(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      expectRecordsRequest().flush({
        result: { report: summary(ATTENTION), limit: 50, hasMore: false },
      });
      await fixture.whenStable();
      expect(text(element)).toContain(INVALID_ANSWER);
      expect(text(element)).not.toContain('Loading');
    });
  });

  describe('the quota, by read', () => {
    it('keeps the page shown under a notice when the next page is refused with a 429, and reads that page again on the next refresh', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;

      button(element, 'Next').click();
      expectRecordsRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      expect(text(element)).toContain(THROTTLED);
      expect(text(element)).toContain('page 1');
      expect(text(element)).toContain('/opt/r1');

      // One request for the tick: the refused page, with its cursor and its snapshot, and not the report as well.
      ticks.next();
      expectNoReportRequest();
      const again = expectRecordsRequest();
      expect(cursorOf(again)).toBe('c1');
      expect(snapshotOf(again)).toBe(FIRST);
      // The notice stays while the read is on its way again: the service has not answered it yet.
      await fixture.whenStable();
      expect(text(element)).toContain(THROTTLED);
      again.flush(page(ATTENTION, 'r2'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(THROTTLED);
      expect(text(element)).toContain('page 2');
      expect(text(element)).toContain('/opt/r2');

      // The tick after it reads the report as every tick does.
      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      await fixture.whenStable();
      expect(text(element)).toContain('page 2');
    });

    it('says that the service limits the key when its first page is refused with a 429, and recovers', async () => {
      const fixture = await open(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      expectRecordsRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      expect(text(element)).toContain(THROTTLED);
      expect(text(element)).not.toContain('Loading');

      ticks.next();
      expectRecordsRequest().flush(page(ATTENTION, 'r1'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(THROTTLED);
      expect(text(element)).toContain('/opt/r1');
    });

    it('keeps the report shown when a refresh is refused with a 429, and reads it again on the next', async () => {
      const fixture = await openWithRecords(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;

      ticks.next();
      expectReportRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      expect(text(element)).toContain(THROTTLED);
      expect(text(element)).toContain('/opt/r1');

      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      await fixture.whenStable();
      expect(text(element)).not.toContain(THROTTLED);
      expect(text(element)).toContain('/opt/r1');
    });

    it('drops a refused page when the reader asks for another', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      expectRecordsRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();

      select(element, 'Attention');
      const filtered = expectRecordsRequest();
      expect(cursorOf(filtered)).toBeNull();
      await fixture.whenStable();
      expect(text(element)).not.toContain(THROTTLED);

      // A tick while the filter's page is on its way reads the report: the refused page is not sent again, and
      // the request for the filter's page is not ended for it.
      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      await fixture.whenStable();
      expect(filtered.cancelled).toBe(false);
      filtered.flush(filteredPage(ATTENTION, 'Attention', 'r5'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r5');
    });

    it('keeps the walk disabled while a newly selected filter is refused with a 429, and reads that filter on the next refresh', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;

      select(element, 'Attention');
      expectRecordsRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      expect(text(element)).toContain(THROTTLED);
      expect(text(element)).toContain(OTHER_FILTER);
      expect(text(element)).toContain('/opt/r1');
      expect(button(element, 'Next').disabled).toBe(true);

      // The cursor of the page shown belongs to the unfiltered walk: no request leaves with it.
      button(element, 'Next').click();
      expectNoRecordsRequest();

      ticks.next();
      const again = expectRecordsRequest();
      expect(severityOf(again)).toBe('Attention');
      expect(cursorOf(again)).toBeNull();
      again.flush(filteredPage(ATTENTION, 'Attention', 'r5', 'c5'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(THROTTLED);
      expect(text(element)).not.toContain(OTHER_FILTER);
      expect(text(element)).toContain('/opt/r5');
      expect(button(element, 'Next').disabled).toBe(false);

      button(element, 'Next').click();
      const next = expectRecordsRequest();
      expect(cursorOf(next)).toBe('c5');
      next.flush(filteredPage(ATTENTION, 'Attention', 'r6'));
    });

    it('says that the service limits the key when its first read of the report is refused with a 429, and recovers', async () => {
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      expectReportRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      expect(text(element)).toContain(THROTTLED);
      expect(text(element)).not.toContain('Loading');

      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      await fixture.whenStable();
      expectRecordsRequest().flush(page(ATTENTION, 'r1'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(THROTTLED);
      expect(text(element)).toContain('/opt/r1');
    });

    it('drops the notice when the read that was refused with a 429 is answered with another refusal', async () => {
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      expectReportRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      expect(text(element)).toContain(THROTTLED);

      ticks.next();
      expectReportRequest().flush(
        { responseStatus: { errorCode: 'NotFound', message: 'x' } },
        { status: 404, statusText: 'Not Found' },
      );
      await fixture.whenStable();
      expect(text(element)).toContain(NO_SUCH_REPORT);
      expect(text(element)).not.toContain(THROTTLED);
    });

    it('keeps the notice while a refused page waits, though a refresh of the report is answered in between', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;

      ticks.next();
      const refresh = expectReportRequest();
      button(element, 'Next').click();
      expectRecordsRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      refresh.flush(answer(ATTENTION));
      await fixture.whenStable();
      expect(text(element)).toContain(THROTTLED);
      expect(text(element)).toContain('page 1');

      ticks.next();
      const again = expectRecordsRequest();
      expect(cursorOf(again)).toBe('c1');
      again.flush(page(ATTENTION, 'r2'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(THROTTLED);
      expect(text(element)).toContain('page 2');
    });

    it('sends the refused page first when both reads were refused, and keeps the notice until the refresh is answered too', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;

      ticks.next();
      const refresh = expectReportRequest();
      button(element, 'Next').click();
      expectRecordsRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      refresh.flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      expect(text(element)).toContain(THROTTLED);

      ticks.next();
      expectNoReportRequest();
      const again = expectRecordsRequest();
      expect(cursorOf(again)).toBe('c1');
      again.flush(page(ATTENTION, 'r2'));
      await fixture.whenStable();
      expect(text(element)).toContain('page 2');
      // The page's answer is not the refresh's: that read is still refused.
      expect(text(element)).toContain(THROTTLED);

      ticks.next();
      expectNoRecordsRequest();
      expectReportRequest().flush(answer(ATTENTION));
      await fixture.whenStable();
      expect(text(element)).not.toContain(THROTTLED);
      expect(text(element)).toContain('page 2');
    });

    it('keeps a refused refresh until it is answered, though a page asked before it arrives', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      const next = expectRecordsRequest();
      ticks.next();
      expectReportRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      expect(text(element)).toContain(THROTTLED);

      next.flush(page(ATTENTION, 'r2'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r2');
      expect(text(element)).toContain(THROTTLED);

      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      await fixture.whenStable();
      expect(text(element)).not.toContain(THROTTLED);
    });

    it.each<[string, object, object, string]>([
      [
        'a 404',
        { responseStatus: { errorCode: 'NotFound', message: 'x' } },
        { status: 404, statusText: 'Not Found' },
        NO_SUCH_REPORT,
      ],
      ['a 2xx that is no answer', {}, { status: 200, statusText: 'OK' }, INVALID_ANSWER],
    ])(
      'keeps a refused page due again when the refresh fails with %s, and shows that failure beside the quota line',
      async (_name, body, init, line) => {
        const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;
        ticks.next();
        const refresh = expectReportRequest();
        button(element, 'Next').click();
        expectRecordsRequest().flush(QUOTA, TOO_MANY);
        await fixture.whenStable();
        refresh.flush(body, init);
        await fixture.whenStable();
        expect(text(element)).toContain(THROTTLED);
        expect(text(element)).toContain(`${REFRESH_FAILED} ${line}`);
        expect(text(element)).toContain('/opt/r1');

        ticks.next();
        expectNoReportRequest();
        const again = expectRecordsRequest();
        expect(cursorOf(again)).toBe('c1');
        again.flush(page(ATTENTION, 'r2'));
        await fixture.whenStable();
        expect(text(element)).not.toContain(THROTTLED);
        expect(text(element)).toContain('page 2');
        // A page is not an answer to the read of the report: its failure stays until a report is answered.
        expect(text(element)).toContain(line);

        ticks.next();
        expectReportRequest().flush(answer(ATTENTION));
        await fixture.whenStable();
        expect(text(element)).not.toContain(line);
        expect(text(element)).not.toContain(REFRESH_FAILED);
      },
    );

    it('drops a refused page once a refresh says the report has no snapshot, and does not bring it back', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;

      ticks.next();
      const refresh = expectReportRequest();
      button(element, 'Next').click();
      expectRecordsRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      refresh.flush(answer(NONE));
      await fixture.whenStable();
      expect(text(element)).toContain(NOT_COLLECTED);
      expect(text(element)).not.toContain('/opt/r1');
      expect(text(element)).not.toContain(THROTTLED);

      // The tick reads the report, not the page of the snapshot the report no longer names.
      ticks.next();
      expectNoRecordsRequest();
      expectReportRequest().flush(answer(NONE));
      await fixture.whenStable();
      expect(text(element)).toContain(NOT_COLLECTED);
      expect(text(element)).not.toContain('/opt/');
    });

    it('drops a refused page once a refresh names a newer snapshot, and reads that snapshot instead', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;

      ticks.next();
      const refresh = expectReportRequest();
      button(element, 'Next').click();
      expectRecordsRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      refresh.flush(answer(createRecordsReport('Clean', NEWER)));
      await fixture.whenStable();
      expect(text(element)).not.toContain(THROTTLED);
      const first = expectRecordsRequest();
      expect(snapshotOf(first)).toBe(NEWER);
      expect(cursorOf(first)).toBeNull();
      first.flush(page(createRecordsReport('Clean', NEWER), 'r9'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r9');

      ticks.next();
      expectNoRecordsRequest();
      expectReportRequest().flush(answer(createRecordsReport('Clean', NEWER)));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r9');
    });

    it('leaves a resent page that is slower than a tick to finish, and sends nothing on that tick', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      expectRecordsRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();

      ticks.next();
      const again = expectRecordsRequest();
      ticks.next();
      expectNoRecordsRequest();
      expectNoReportRequest();
      expect(again.cancelled).toBe(false);
      again.flush(page(ATTENTION, 'r2'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(THROTTLED);
      expect(text(element)).toContain('page 2');
      expect(text(element)).toContain('/opt/r2');
    });

    it('leaves a resent read of the report that is slower than a tick to finish, and sends nothing on that tick', async () => {
      const fixture = await openWithRecords(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      ticks.next();
      expectReportRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();

      ticks.next();
      const again = expectReportRequest();
      ticks.next();
      expectNoReportRequest();
      expectNoRecordsRequest();
      expect(again.cancelled).toBe(false);
      again.flush(answer(ATTENTION));
      await fixture.whenStable();
      expect(text(element)).not.toContain(THROTTLED);
      expect(text(element)).toContain('/opt/r1');
    });

    it('keeps a page refused again due, under the notice', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      expectRecordsRequest().flush(QUOTA, TOO_MANY);
      ticks.next();
      expectRecordsRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      expect(text(element)).toContain(THROTTLED);

      ticks.next();
      expectNoReportRequest();
      expectRecordsRequest().flush(page(ATTENTION, 'r2'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(THROTTLED);
      expect(text(element)).toContain('page 2');
    });
  });

  describe('a busy service, by read', () => {
    afterEach(() => vi.useRealTimers());
    /** Sets the wall clock, which the page shows times by and does not measure a wait by. */
    const setWallClock = (iso: string) =>
      vi.useFakeTimers({ toFake: ['Date'], now: new Date(iso) });
    const notice = (element: HTMLElement) => element.querySelector('[role=status]')?.textContent;
    const HOUR = { ...UNAVAILABLE, headers: { 'Retry-After': '3600' } };
    const GONE_STATUS = { status: 410, statusText: 'Gone' };

    it('keeps the page shown under a notice of its own when the next page is refused as busy, and reads that page again on a refresh after the Retry-After', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;

      button(element, 'Next').click();
      expectRecordsRequest().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();
      expect(text(element)).toContain(SERVICE_BUSY);
      expect(text(element)).not.toContain(THROTTLED);
      expect(text(element)).not.toContain('no place');
      expect(text(element)).toContain('page 1');
      expect(text(element)).toContain('/opt/r1');
      expect(badge(element)).toBe('Needs attention');

      // A refresh inside the Retry-After sends nothing, the report's read neither.
      later(4.999);
      ticks.next();
      expectNoRecordsRequest();
      expectNoReportRequest();

      // One request for the tick after it: the refused page, with its cursor and its snapshot.
      later(0.001);
      ticks.next();
      expectNoReportRequest();
      const again = expectRecordsRequest();
      expect(cursorOf(again)).toBe('c1');
      expect(snapshotOf(again)).toBe(FIRST);
      await fixture.whenStable();
      expect(text(element)).toContain(SERVICE_BUSY);
      again.flush(page(ATTENTION, 'r2'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(SERVICE_BUSY);
      expect(text(element)).toContain('page 2');
      expect(text(element)).toContain('/opt/r2');

      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      await fixture.whenStable();
      expect(text(element)).toContain('page 2');
    });

    it('says that the service is busy when its first read of the report is refused, and recovers with the report and its first page', async () => {
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      expectReportRequest().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();
      expect(text(element)).toContain(SERVICE_BUSY);
      expect(text(element)).not.toContain('no place');

      later(5);
      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      await fixture.whenStable();
      expect(text(element)).not.toContain(SERVICE_BUSY);
      expect(badge(element)).toBe('Needs attention');
      expectRecordsRequest().flush(page(ATTENTION, 'r1'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r1');
    });

    it('says that the service is busy when its first page is refused, and recovers', async () => {
      const fixture = await open(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      expectRecordsRequest().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();
      expect(text(element)).toContain(SERVICE_BUSY);
      expect(text(element)).not.toContain('Loading');
      expect(badge(element)).toBe('Needs attention');

      later(5);
      ticks.next();
      expectRecordsRequest().flush(page(ATTENTION, 'r1'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(SERVICE_BUSY);
      expect(text(element)).toContain('/opt/r1');
    });

    it('keeps the report, its rows, the filter and the walk when a refresh is refused as busy, and reads the report again on the next', async () => {
      const fixture = await open(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      expectRecordsRequest().flush(page(ATTENTION, 'r1'));
      await fixture.whenStable();
      select(element, 'Attention');
      expectRecordsRequest().flush(filteredPage(ATTENTION, 'Attention', 'r1', 'c1'));
      await fixture.whenStable();
      button(element, 'Next').click();
      expectRecordsRequest().flush(filteredPage(ATTENTION, 'Attention', 'r2'));
      await fixture.whenStable();

      ticks.next();
      expectReportRequest().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();
      expect(text(element)).toContain(SERVICE_BUSY);
      expect(text(element)).not.toContain(REFRESH_FAILED);
      expect(text(element)).toContain('page 2');
      expect(text(element)).toContain('/opt/r2');
      expect(element.querySelector('select')!.value).toBe('Attention');
      expect(button(element, 'Previous').disabled).toBe(false);

      // A refresh inside the Retry-After sends nothing; the one after it reads the report.
      later(4.999);
      ticks.next();
      expectNoRecordsRequest();
      expectNoReportRequest();
      later(0.001);
      ticks.next();
      expectNoRecordsRequest();
      expectReportRequest().flush(answer(ATTENTION));
      await fixture.whenStable();
      expect(text(element)).not.toContain(SERVICE_BUSY);
      expect(text(element)).toContain('page 2');
      expect(text(element)).toContain('/opt/r2');
    });

    it('shows the line of the last refusal when a busy page is refused by the quota on its next read', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      expectRecordsRequest().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();

      later(5);
      ticks.next();
      expectRecordsRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      expect(text(element)).toContain(THROTTLED);
      expect(text(element)).not.toContain(SERVICE_BUSY);

      // The quota's line is read again on the next refresh, without a Retry-After to wait for.
      ticks.next();
      const again = expectRecordsRequest();
      expect(cursorOf(again)).toBe('c1');
      again.flush(page(ATTENTION, 'r2'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(THROTTLED);
      expect(text(element)).toContain('page 2');
    });

    it('drops a page refused as busy when the reader asks for another, and sends that one at once', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      expectRecordsRequest().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();

      select(element, 'Attention');
      const asked = expectRecordsRequest();
      expect(cursorOf(asked)).toBeNull();
      expect(severityOf(asked)).toBe('Attention');
      asked.flush(filteredPage(ATTENTION, 'Attention', 'r3'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(SERVICE_BUSY);
      expect(text(element)).toContain('/opt/r3');
    });

    // Under the interceptor a 503 of another code opens the error page (the suite of the sign-out below has it);
    // the page itself has no line for a failure of the server, and none of the busy service's either.
    it('takes a 503 with another code as no busy service', async () => {
      const fixture = await openWithRecords(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      ticks.next();
      expectReportRequest().flush(
        { responseStatus: { errorCode: 'SnapshotUnavailable', message: 'no snapshot' } },
        UNAVAILABLE,
      );
      await fixture.whenStable();
      expect(text(element)).not.toContain(SERVICE_BUSY);
      expect(text(element)).toContain('/opt/r1');
      // No Retry-After is waited for: the next refresh reads again.
      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
    });

    it('sends nothing after the page is left while a read waits', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      expectRecordsRequest().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();

      fixture.destroy();
      later(5);
      ticks.next();
      expectNoRecordsRequest();
      expectNoReportRequest();
    });

    describe('with two reads refused', () => {
      it("keeps a page's wait when the report's read is refused by the quota after it", async () => {
        const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;
        ticks.next();
        const report = expectReportRequest();
        button(element, 'Next').click();
        const records = expectRecordsRequest();
        later(58);
        records.flush(BUSY, UNAVAILABLE);
        later(1);
        report.flush(QUOTA, TOO_MANY);
        await fixture.whenStable();

        // Second 60 is two seconds after the busy answer, whose wait the 429 did not end.
        later(1);
        ticks.next();
        expectNoReportRequest();
        expectNoRecordsRequest();

        later(3);
        ticks.next();
        expectNoReportRequest();
        const again = expectRecordsRequest();
        expect(cursorOf(again)).toBe('c1');
        expect(snapshotOf(again)).toBe(FIRST);
        again.flush(page(ATTENTION, 'r2'));
        await fixture.whenStable();
        expect(text(element)).toContain('page 2');
      });

      it("keeps the report's wait when a page is refused by the quota after it", async () => {
        const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;
        ticks.next();
        expectReportRequest().flush(BUSY, UNAVAILABLE);
        await fixture.whenStable();
        later(1);
        button(element, 'Next').click();
        expectRecordsRequest().flush(QUOTA, TOO_MANY);
        await fixture.whenStable();

        later(1);
        ticks.next();
        expectNoReportRequest();
        expectNoRecordsRequest();

        // After the wait the page due again goes first, and alone, as on every tick.
        later(3);
        ticks.next();
        expectNoReportRequest();
        const again = expectRecordsRequest();
        expect(cursorOf(again)).toBe('c1');
        again.flush(page(ATTENTION, 'r2'));
        await fixture.whenStable();
        ticks.next();
        expectReportRequest().flush(answer(ATTENTION));
      });

      it('keeps the longer of two waits when the shorter is answered later', async () => {
        const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;
        ticks.next();
        const report = expectReportRequest();
        button(element, 'Next').click();
        expectRecordsRequest().flush(BUSY, HOUR);
        later(1);
        report.flush(BUSY, UNAVAILABLE);
        await fixture.whenStable();

        later(59);
        ticks.next();
        expectNoReportRequest();
        expectNoRecordsRequest();

        later(3540);
        ticks.next();
        expectNoReportRequest();
        const again = expectRecordsRequest();
        expect(cursorOf(again)).toBe('c1');
        again.flush(page(ATTENTION, 'r2'));
      });

      it('shows the notice of the refusal that arrived last, and the other again once that one is answered', async () => {
        const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;
        ticks.next();
        expectReportRequest().flush(QUOTA, TOO_MANY);
        await fixture.whenStable();
        expect(notice(element)).toBe(THROTTLED);

        button(element, 'Next').click();
        expectRecordsRequest().flush(BUSY, UNAVAILABLE);
        await fixture.whenStable();
        expect(notice(element)).toBe(SERVICE_BUSY);

        later(5);
        ticks.next();
        expectRecordsRequest().flush(page(ATTENTION, 'r2'));
        await fixture.whenStable();
        expect(notice(element)).toBe(THROTTLED);
        expect(text(element)).toContain('page 2');

        ticks.next();
        expectReportRequest().flush(answer(ATTENTION));
        await fixture.whenStable();
        expect(notice(element)).toBeUndefined();
      });

      it("shows the quota's notice when a page is refused by it after the report was refused as busy", async () => {
        const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;
        ticks.next();
        expectReportRequest().flush(BUSY, UNAVAILABLE);
        await fixture.whenStable();
        expect(notice(element)).toBe(SERVICE_BUSY);

        button(element, 'Next').click();
        expectRecordsRequest().flush(QUOTA, TOO_MANY);
        await fixture.whenStable();
        expect(notice(element)).toBe(THROTTLED);

        later(5);
        ticks.next();
        expectRecordsRequest().flush(page(ATTENTION, 'r2'));
        await fixture.whenStable();
        expect(notice(element)).toBe(SERVICE_BUSY);
        ticks.next();
        expectReportRequest().flush(answer(ATTENTION));
      });
    });

    describe('a cursor refused while the report waits', () => {
      it('ends the walk at once and reads the report on the tick after the wait, then its first page', async () => {
        const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;
        ticks.next();
        expectReportRequest().flush(BUSY, UNAVAILABLE);
        await fixture.whenStable();
        later(1);
        button(element, 'Next').click();
        expectRecordsRequest().flush(GONE, GONE_STATUS);
        await fixture.whenStable();
        // The report is not read at once, as it is without a wait: the service has just said that it is busy.
        expectNoReportRequest();
        expect(text(element)).not.toContain('/opt/r1');
        expect(notice(element)).toBe(SERVICE_BUSY);

        later(3.999);
        ticks.next();
        expectNoReportRequest();
        expectNoRecordsRequest();
        later(0.001);
        ticks.next();
        expectNoRecordsRequest();
        expectReportRequest().flush(answer(ATTENTION));
        await fixture.whenStable();
        const first = expectRecordsRequest();
        expect(cursorOf(first)).toBeNull();
        expect(snapshotOf(first)).toBe(FIRST);
        first.flush(page(ATTENTION, 'r1'));
        await fixture.whenStable();
        expect(text(element)).toContain('page 1');
        expect(notice(element)).toBeUndefined();
      });

      it('does so for a page that was on its way before the report was refused', async () => {
        const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;
        button(element, 'Next').click();
        const next = expectRecordsRequest();
        ticks.next();
        expectReportRequest().flush(BUSY, UNAVAILABLE);
        await fixture.whenStable();
        later(1);
        next.flush(GONE, GONE_STATUS);
        await fixture.whenStable();
        expectNoReportRequest();

        later(4);
        ticks.next();
        expectReportRequest().flush(answer(ATTENTION));
        await fixture.whenStable();
        const first = expectRecordsRequest();
        expect(cursorOf(first)).toBeNull();
        first.flush(page(ATTENTION, 'r1'));
      });

      it('lets the reader ask for another filter meanwhile, which goes at once', async () => {
        const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;
        ticks.next();
        expectReportRequest().flush(BUSY, UNAVAILABLE);
        await fixture.whenStable();
        select(element, 'Attention');
        const asked = expectRecordsRequest();
        expect(severityOf(asked)).toBe('Attention');
        asked.flush(filteredPage(ATTENTION, 'Attention', 'r3'));
        await fixture.whenStable();
        expect(text(element)).toContain('/opt/r3');
        later(5);
        ticks.next();
        expectReportRequest().flush(answer(ATTENTION));
      });

      it('reads the report at once for a cursor refused while the report is refused by the quota, as before', async () => {
        const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;
        ticks.next();
        expectReportRequest().flush(QUOTA, TOO_MANY);
        await fixture.whenStable();
        button(element, 'Next').click();
        expectRecordsRequest().flush(GONE, GONE_STATUS);
        expectReportRequest().flush(answer(ATTENTION));
        await fixture.whenStable();
        expectRecordsRequest().flush(page(ATTENTION, 'r1'));
      });
    });

    it('reads a page asked for late in the interval on the second refresh, the first being inside its wait', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      // The reader asks at second 48, and the service refuses after the ten seconds a request waits for a place.
      later(48);
      button(element, 'Next').click();
      const asked = expectRecordsRequest();
      later(10);
      asked.flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();

      later(2);
      ticks.next();
      expectNoReportRequest();
      expectNoRecordsRequest();
      expect(notice(element)).toBe(SERVICE_BUSY);

      later(60);
      ticks.next();
      const again = expectRecordsRequest();
      expect(cursorOf(again)).toBe('c1');
      again.flush(page(ATTENTION, 'r2'));
      await fixture.whenStable();
      expect(text(element)).toContain('page 2');
    });

    it('reads again on the first refresh after a Retry-After of an hour, and not before', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      ticks.next();
      expectReportRequest().flush(BUSY, HOUR);
      await fixture.whenStable();
      later(3599.999);
      ticks.next();
      expectNoReportRequest();
      later(0.001);
      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
    });

    it('reads on the next refresh after it recovered, whatever the wall clock was set to meanwhile', async () => {
      setWallClock('2026-11-05T12:20:00Z');
      const fixture = await openWithRecords(ATTENTION);
      ticks.next();
      expectReportRequest().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();
      later(5);
      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      await fixture.whenStable();

      // An hour back: a wait kept as a time of the wall clock would last until that clock caught up.
      setWallClock('2026-11-05T11:20:05Z');
      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
    });

    it('waits out the Retry-After by the elapsed clock when the wall clock is set ahead, and reads after a 429 with it set back', async () => {
      setWallClock('2026-11-05T12:20:00Z');
      const fixture = await openWithRecords(ATTENTION);
      ticks.next();
      expectReportRequest().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();
      setWallClock('2026-11-05T13:20:00Z');
      later(4.999);
      ticks.next();
      expectNoReportRequest();
      later(0.001);
      ticks.next();
      expectReportRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();

      setWallClock('2026-11-05T11:20:00Z');
      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
    });

    it('opens another report at once while the report before it waits out a busy service', async () => {
      const fixture = await open();
      expectReportRequest().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();

      fixture.componentRef.setInput('name', 'status');
      await fixture.whenStable();
      backend.expectOne('/api/reports/status').flush(answer({ ...TEXT, name: 'status' }));
      await fixture.whenStable();
      expect(text(fixture.nativeElement as HTMLElement)).not.toContain(SERVICE_BUSY);
      // The Retry-After was the other report's: the next refresh reads this one.
      ticks.next();
      backend.expectOne('/api/reports/status').flush(answer({ ...TEXT, name: 'status' }));
    });
  });

  describe('a failure, by read', () => {
    it('keeps the failure of a refresh when a page asked before it arrives, until a report is answered', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      const next = expectRecordsRequest();
      ticks.next();
      expectReportRequest().flush(
        { responseStatus: { errorCode: 'NotFound', message: 'x' } },
        { status: 404, statusText: 'Not Found' },
      );
      await fixture.whenStable();
      expect(text(element)).toContain(`${REFRESH_FAILED} ${NO_SUCH_REPORT}`);
      expect(text(element)).toContain('/opt/r1');

      next.flush(page(ATTENTION, 'r2'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r2');
      expect(text(element)).toContain(NO_SUCH_REPORT);

      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      await fixture.whenStable();
      expect(text(element)).not.toContain(NO_SUCH_REPORT);
      expect(text(element)).toContain('/opt/r2');
    });

    it('keeps the failure of a page through a report that agrees, and drops it when the walk ends', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      expectRecordsRequest().flush(FORBIDDEN, { status: 403, statusText: 'Forbidden' });
      await fixture.whenStable();
      expect(text(element)).toContain('refused by the service');
      expect(text(element)).toContain('/opt/r1');
      expect(text(element)).toContain('page 1');

      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      await fixture.whenStable();
      expect(text(element)).toContain('refused by the service');
      expect(text(element)).toContain('/opt/r1');

      // Another state of the report ends the walk, and the failure of a page of it with the walk.
      ticks.next();
      expectReportRequest().flush(answer(createRecordsReport('Attention', NEWER)));
      await fixture.whenStable();
      expect(text(element)).not.toContain('refused by the service');
      expect(text(element)).toContain('Loading records…');
      expectRecordsRequest().flush(page(createRecordsReport('Attention', NEWER), 'r9'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r9');
    });

    it('drops the failure of a page once rows are shown', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      expectRecordsRequest().flush(FORBIDDEN, { status: 403, statusText: 'Forbidden' });
      await fixture.whenStable();
      expect(text(element)).toContain('refused by the service');

      button(element, 'Next').click();
      expectRecordsRequest().flush(page(ATTENTION, 'r2'));
      await fixture.whenStable();
      expect(text(element)).not.toContain('refused by the service');
      expect(text(element)).toContain('page 2');
    });

    // The rows of the filter before stay, with the walk disabled: without another read the page would stay between
    // the two filters until the reader selected again.
    it.each<[string, object, object, string]>([
      ['a 403', FORBIDDEN, { status: 403, statusText: 'Forbidden' }, 'refused by the service'],
      ['a 2xx that is no answer', {}, { status: 200, statusText: 'OK' }, INVALID_ANSWER],
    ])(
      'reads the filter selected again after the next tick when its first page failed with %s',
      async (_name, body, init, line) => {
        const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;
        select(element, 'Attention');
        expectRecordsRequest().flush(body, init);
        await fixture.whenStable();
        expect(text(element)).toContain(line);
        expect(text(element)).toContain('/opt/r1');
        expect(text(element)).toContain(OTHER_FILTER);
        expect(button(element, 'Next').disabled).toBe(true);
        expect(element.querySelector('select')!.value).toBe('Attention');

        ticks.next();
        expectNoRecordsRequest();
        expectReportRequest().flush(answer(ATTENTION));
        const again = expectRecordsRequest();
        expect(severityOf(again)).toBe('Attention');
        expect(cursorOf(again)).toBeNull();
        expect(snapshotOf(again)).toBe(FIRST);
        await fixture.whenStable();
        // The rows of the filter before stay until those of the filter selected arrive.
        expect(text(element)).toContain('/opt/r1');
        again.flush(filteredPage(ATTENTION, 'Attention', 'r5', 'c5'));
        await fixture.whenStable();
        expect(text(element)).toContain('/opt/r5');
        expect(text(element)).not.toContain(line);
        expect(text(element)).not.toContain(OTHER_FILTER);
        expect(button(element, 'Next').disabled).toBe(false);

        // The filters agree again: the tick after it reads the report alone.
        ticks.next();
        expectReportRequest().flush(answer(ATTENTION));
        await fixture.whenStable();
        expect(text(element)).toContain('/opt/r5');
      },
    );

    // The records route answers 404 for a text report as well as for a name it does not know.
    it("shows the service's message for a 404 of the records, and reads the first page again on the tick", async () => {
      const fixture = await open(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      expectRecordsRequest().flush(
        { responseStatus: { errorCode: 'NotFound', message: 'layout has no records' } },
        { status: 404, statusText: 'Not Found' },
      );
      await fixture.whenStable();
      expect(text(element)).toContain('layout has no records');
      expect(text(element)).not.toContain(NO_SUCH_REPORT);
      expect(text(element)).not.toContain('Loading');
      expect(badge(element)).toBe('Needs attention');

      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      expectRecordsRequest().flush(page(ATTENTION, 'r1'));
      await fixture.whenStable();
      expect(text(element)).not.toContain('layout has no records');
      expect(text(element)).toContain('/opt/r1');
    });

    it('shows the failure of a refresh over the report shown, with its own line', async () => {
      const fixture = await openWithRecords(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      ticks.next();
      expectReportRequest().flush(FORBIDDEN, { status: 403, statusText: 'Forbidden' });
      await fixture.whenStable();
      expect(element.querySelector('[role=alert]')?.textContent?.trim()).toBe(
        `${REFRESH_FAILED} refused by the service`,
      );
      expect(text(element)).toContain('/opt/r1');
      expect(badge(element)).toBe('Needs attention');
    });

    it('leaves the failure and the refusal of one report when the route opens another', async () => {
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      expectReportRequest().flush(FORBIDDEN, { status: 403, statusText: 'Forbidden' });
      await fixture.whenStable();
      expect(text(element)).toContain('refused by the service');
      ticks.next();
      expectReportRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      expect(text(element)).toContain(THROTTLED);

      fixture.componentRef.setInput('name', 'assets');
      await fixture.whenStable();
      expect(text(element)).not.toContain('refused by the service');
      expect(text(element)).not.toContain(THROTTLED);
      expect(text(element)).toContain('Loading…');
      backend.expectOne('/api/reports/assets').flush(answer({ ...NONE, name: 'assets' }));
    });

    // Status 0 and 5xx open the error page through the interceptor, which this page does not stand beside.
    it.each([0, 500, 503])(
      'has no line of its own for a read that fails with status %i',
      async (status) => {
        const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;
        button(element, 'Next').click();
        expectRecordsRequest().flush(FORBIDDEN, { status, statusText: 'X' });
        ticks.next();
        expectReportRequest().flush(FORBIDDEN, { status, statusText: 'X' });
        await fixture.whenStable();
        expect(element.querySelector('[role=alert]')).toBeNull();
        expect(text(element)).toContain('/opt/r1');
      },
    );

    describe('a 2xx that is no answer', () => {
      it('stands where the page was loading on the first read of the report, and the next tick recovers', async () => {
        const fixture = await open();
        const element = fixture.nativeElement as HTMLElement;
        expectReportRequest().flush({});
        await fixture.whenStable();
        expect(element.querySelector('[role=alert]')?.textContent?.trim()).toBe(INVALID_ANSWER);
        expect(text(element)).not.toContain('Loading');
        expect(text(element)).not.toContain('status 200');

        ticks.next();
        expectReportRequest().flush(answer(NONE));
        await fixture.whenStable();
        expect(text(element)).not.toContain(INVALID_ANSWER);
        expect(text(element)).toContain(NOT_COLLECTED);
      });

      it('stands where the records were loading on the first page, and the next tick recovers', async () => {
        const fixture = await open(ATTENTION);
        const element = fixture.nativeElement as HTMLElement;
        expectRecordsRequest().flush({
          responseStatus: { errorCode: 'Fault', message: 'a message under a 200' },
        });
        await fixture.whenStable();
        expect(text(element)).toContain(INVALID_ANSWER);
        expect(text(element)).not.toContain('a message under a 200');
        expect(text(element)).not.toContain('Loading');
        expect(badge(element)).toBe('Needs attention');

        ticks.next();
        expectReportRequest().flush(answer(ATTENTION));
        expectRecordsRequest().flush(page(ATTENTION, 'r1'));
        await fixture.whenStable();
        expect(text(element)).not.toContain(INVALID_ANSWER);
        expect(text(element)).toContain('/opt/r1');
      });

      it('says over the report shown that the refresh failed, and the next tick recovers', async () => {
        const fixture = await openWithRecords(ATTENTION);
        const element = fixture.nativeElement as HTMLElement;
        ticks.next();
        expectReportRequest().flush({ result: null });
        await fixture.whenStable();
        expect(text(element)).toContain(`${REFRESH_FAILED} ${INVALID_ANSWER}`);
        expect(text(element)).toContain('/opt/r1');

        ticks.next();
        expectReportRequest().flush(answer(ATTENTION));
        await fixture.whenStable();
        expect(text(element)).not.toContain(REFRESH_FAILED);
        expect(text(element)).not.toContain(INVALID_ANSWER);
        expect(text(element)).toContain('/opt/r1');
      });

      // An error envelope under a 200 says nothing of the cursor's walk, whatever field it names.
      it('shows its line and reads no report when its error envelope names the cursor, on a first page', async () => {
        const fixture = await open(ATTENTION);
        const element = fixture.nativeElement as HTMLElement;
        expectRecordsRequest().flush(refusedField('cursor'));
        await fixture.whenStable();
        expectNoReportRequest();
        expect(text(element)).toContain(INVALID_ANSWER);
        expect(text(element)).not.toContain('Loading');
      });

      it('shows its line and reads no report when its error envelope names the cursor, on a later page', async () => {
        const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;
        button(element, 'Next').click();
        expectRecordsRequest().flush(refusedField('cursor'));
        await fixture.whenStable();
        expectNoReportRequest();
        expect(text(element)).toContain(INVALID_ANSWER);
        expect(text(element)).toContain('page 1');
        expect(text(element)).toContain('/opt/r1');
        expect(text(element)).not.toContain(SAME_CAPTURE);
      });
    });
  });

  describe('a refused cursor or pin ends the walk', () => {
    const REFUSALS: [string, object, object][] = [
      ['a 410', GONE, { status: 410, statusText: 'Gone' }],
      ['a 400 that names the cursor', refusedField('cursor'), BAD_REQUEST],
      ['a 400 that names the snapshot', refusedField('snapshot'), BAD_REQUEST],
      ['a 400 that names the cursor without a message', refusedField('cursor', ''), BAD_REQUEST],
    ];

    it.each(REFUSALS)(
      'drops the rows and reads the report at once when a cursor is refused with %s, and says that the first page is of the same capture',
      async (_name, body, init) => {
        const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;

        button(element, 'Next').click();
        expectRecordsRequest().flush(body, init);
        await fixture.whenStable();
        expect(text(element)).not.toContain('/opt/r1');
        // The refusal has no line of its own: the first page follows.
        expect(element.querySelector('[role=alert]')).toBeNull();
        expectReportRequest().flush(answer(ATTENTION));
        await fixture.whenStable();

        const restart = expectRecordsRequest();
        expect(cursorOf(restart)).toBeNull();
        expect(snapshotOf(restart)).toBe(FIRST);
        restart.flush(page(ATTENTION, 'r1', 'c1'));
        await fixture.whenStable();
        expect(text(element)).toContain(SAME_CAPTURE);
        expect(text(element)).not.toContain(NEWER_CAPTURE);
        expect(text(element)).toContain('page 1');
        expect(text(element)).toContain('/opt/r1');

        // The notice is of the first page: the next move ends it.
        button(element, 'Next').click();
        expectRecordsRequest().flush(page(ATTENTION, 'r2'));
        await fixture.whenStable();
        expect(text(element)).toContain('page 2');
        expect(text(element)).not.toContain(SAME_CAPTURE);
      },
    );

    it('says that a newer capture is available when the report read after a refused cursor names one', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;

      button(element, 'Next').click();
      expectRecordsRequest().flush(GONE, { status: 410, statusText: 'Gone' });
      await fixture.whenStable();
      expectReportRequest().flush(answer(createRecordsReport('Attention', NEWER)));
      await fixture.whenStable();

      const restart = expectRecordsRequest();
      expect(cursorOf(restart)).toBeNull();
      expect(snapshotOf(restart)).toBe(NEWER);
      restart.flush(page(createRecordsReport('Attention', NEWER), 'r9', 'c9'));
      await fixture.whenStable();
      expect(text(element)).toContain(NEWER_CAPTURE);
      expect(text(element)).not.toContain(SAME_CAPTURE);
      expect(text(element)).toContain('page 1');
      expect(text(element)).toContain('/opt/r9');

      // A filter change ends the notice as a move does.
      select(element, 'Attention');
      expectRecordsRequest().flush(
        filteredPage(createRecordsReport('Attention', NEWER), 'Attention', 'r5'),
      );
      await fixture.whenStable();
      expect(text(element)).not.toContain(NEWER_CAPTURE);
    });

    it('leaves a read of the report that is on its way to answer a refused cursor', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      ticks.next();
      const refresh = expectReportRequest();
      button(element, 'Next').click();
      expectRecordsRequest().flush(GONE, { status: 410, statusText: 'Gone' });
      await fixture.whenStable();
      expectNoReportRequest();
      expect(refresh.cancelled).toBe(false);

      refresh.flush(answer(ATTENTION));
      const restart = expectRecordsRequest();
      expect(cursorOf(restart)).toBeNull();
      restart.flush(page(ATTENTION, 'r1'));
      await fixture.whenStable();
      expect(text(element)).toContain(SAME_CAPTURE);
    });

    // The read of the report that follows a refused cursor is the recovery: while it is on its way the page does
    // not say that the records wait for the next refresh, since its answer starts the first page without one.
    it.each(['sent for the refused cursor', 'already on its way'])(
      'does not say that records reload on the next refresh while the read of the report is %s',
      async (state) => {
        const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;
        if (state === 'already on its way') {
          ticks.next();
        }
        button(element, 'Next').click();
        expectRecordsRequest().flush(GONE, { status: 410, statusText: 'Gone' });
        await fixture.whenStable();
        const recovery = expectReportRequest();
        expect(text(element)).not.toContain('/opt/r1');
        expect(text(element)).not.toContain(RELOAD);

        recovery.flush(answer(ATTENTION));
        const first = expectRecordsRequest();
        await fixture.whenStable();
        expect(text(element)).toContain('Loading records…');
        expect(text(element)).not.toContain(RELOAD);
        first.flush(page(ATTENTION, 'r1', 'c1'));
        await fixture.whenStable();
        expect(text(element)).toContain(SAME_CAPTURE);
      },
    );

    it('says that records reload on the next refresh until that refresh starts', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      expectRecordsRequest().flush(GONE, { status: 410, statusText: 'Gone' });
      expectReportRequest().flush(FORBIDDEN, { status: 403, statusText: 'Forbidden' });
      await fixture.whenStable();
      expect(text(element)).toContain(RELOAD);

      ticks.next();
      const refresh = expectReportRequest();
      await fixture.whenStable();
      expect(text(element)).not.toContain(RELOAD);
      // The route changes while that read is on its way: the other report's read is the one the page waits for.
      fixture.componentRef.setInput('name', 'assets');
      await fixture.whenStable();
      expect(refresh.cancelled).toBe(true);
      backend
        .expectOne('/api/reports/assets')
        .flush(answer({ ...createRecordsReport('Clean', NEWER), name: 'assets' }));
      const first = backend.expectOne((request) => request.url === '/api/reports/assets/records');
      first.flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      expect(text(element)).not.toContain(RELOAD);
    });

    // The rows are gone and nothing is on its way: the page does not say that records are loading.
    it('says that records reload on the next refresh when the read after a refused cursor fails', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      button(element, 'Next').click();
      expectRecordsRequest().flush(GONE, { status: 410, statusText: 'Gone' });
      await fixture.whenStable();
      expectReportRequest().flush({ result: {} });
      await fixture.whenStable();
      expectNoRecordsRequest();
      expect(text(element)).toContain(`${REFRESH_FAILED} ${INVALID_ANSWER}`);
      expect(text(element)).not.toContain('Loading');
      expect(text(element)).toContain(RELOAD);

      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      const first = expectRecordsRequest();
      await fixture.whenStable();
      expect(text(element)).toContain('Loading records…');
      expect(text(element)).not.toContain(RELOAD);
      first.flush(page(ATTENTION, 'r1'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r1');
      expect(text(element)).not.toContain(RELOAD);
    });

    it('still reads the first page after a refused cursor when the read of the report is refused with a 429', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;

      button(element, 'Next').click();
      expectRecordsRequest().flush(GONE, { status: 410, statusText: 'Gone' });
      await fixture.whenStable();
      expectReportRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      expect(text(element)).toContain(THROTTLED);
      expect(text(element)).not.toContain('/opt/r1');
      // The quota line says that the page reads again; the records have no line beside it.
      expect(text(element)).not.toContain('Loading');
      expect(text(element)).not.toContain(RELOAD);

      ticks.next();
      expectReportRequest().flush(answer(ATTENTION));
      await fixture.whenStable();
      const restart = expectRecordsRequest();
      expect(cursorOf(restart)).toBeNull();
      expect(snapshotOf(restart)).toBe(FIRST);
      restart.flush(page(ATTENTION, 'r1', 'c1'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(THROTTLED);
      expect(text(element)).toContain(SAME_CAPTURE);
      expect(text(element)).toContain('page 1');
    });

    // A first page carries no cursor, so its refusal is the pin's. Reading the report again at once would ask for
    // the same page with the same pin, without an end while the service refuses.
    it.each<[string, object, object, string]>([
      ['a 410', GONE, { status: 410, statusText: 'Gone' }, 'expired'],
      [
        'a 400 with a message',
        refusedField('snapshot', 'no such snapshot'),
        BAD_REQUEST,
        'no such snapshot',
      ],
      [
        'a 400 with an empty message',
        refusedField('snapshot', ''),
        BAD_REQUEST,
        'The request failed with status 400.',
      ],
    ])(
      'sends one read of the report a tick while the pin of a first page is refused with %s',
      async (_name, body, init, line) => {
        const fixture = await open(ATTENTION);
        const element = fixture.nativeElement as HTMLElement;
        for (let refusal = 0; refusal < 3; refusal++) {
          expectRecordsRequest().flush(body, init);
          await fixture.whenStable();
          expectNoReportRequest();
          expectNoRecordsRequest();
          expect(text(element)).toContain(line);
          expect(text(element)).not.toContain('Loading');
          expect(text(element)).not.toContain(RELOAD);
          expect(badge(element)).toBe('Needs attention');

          ticks.next();
          expectNoRecordsRequest();
          expectReportRequest().flush(answer(ATTENTION));
          await fixture.whenStable();
        }
        const first = expectRecordsRequest();
        expect(cursorOf(first)).toBeNull();
        first.flush(page(ATTENTION, 'r1'));
        await fixture.whenStable();
        expect(text(element)).not.toContain(line);
        expect(text(element)).toContain('/opt/r1');
        // No rows were shown before these.
        expect(text(element)).not.toContain(SAME_CAPTURE);
      },
    );

    // A read of the report that was on its way when a first page failed is not the tick the page waits for: its
    // answer is shown, and the page is not asked for again before the next tick.
    it.each<[string, object, object]>([
      ['a 410', GONE, { status: 410, statusText: 'Gone' }],
      ['a 400 without a message', refusedField('snapshot', ''), BAD_REQUEST],
    ])(
      'does not ask again for a first page whose pin was refused with %s when a refresh answers before the tick',
      async (_name, body, init) => {
        const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
        const element = fixture.nativeElement as HTMLElement;
        ticks.next();
        const refresh = expectReportRequest();
        select(element, 'Attention');
        expectRecordsRequest().flush(body, init);
        await fixture.whenStable();

        refresh.flush(answer({ ...ATTENTION, stale: true }));
        await fixture.whenStable();
        expectNoRecordsRequest();
        expect(text(element)).toContain('(stale)');

        ticks.next();
        expectNoRecordsRequest();
        expectReportRequest().flush(answer({ ...ATTENTION, stale: true }));
        const again = expectRecordsRequest();
        expect(snapshotOf(again)).toBe(FIRST);
        expect(severityOf(again)).toBe('Attention');
        expect(cursorOf(again)).toBeNull();
        again.flush(filteredPage(ATTENTION, 'Attention', 'r5'));
        await fixture.whenStable();
        expect(text(element)).toContain('/opt/r5');
      },
    );

    // What a failed first page waits for is the tick on the same report. Another state of the report, and a page
    // the reader asks for, are read at once.
    it.each<[string, Report]>([
      ['a newer capture', createRecordsReport('Attention', NEWER)],
      ['another verdict of the same capture', createRecordsReport('Unreadable')],
    ])(
      'reads the first page at once when a refresh answers %s after a refused pin',
      async (_name, changed) => {
        const fixture = await open(ATTENTION);
        const element = fixture.nativeElement as HTMLElement;
        ticks.next();
        const refresh = expectReportRequest();
        expectRecordsRequest().flush(refusedField('snapshot', 'no such snapshot'), BAD_REQUEST);
        await fixture.whenStable();
        expect(text(element)).toContain('no such snapshot');

        refresh.flush(answer(changed));
        await fixture.whenStable();
        expect(text(element)).not.toContain('no such snapshot');
        const first = expectRecordsRequest();
        expect(snapshotOf(first)).toBe(changed['snapshotId']);
        first.flush(page(changed, 'r9'));
        await fixture.whenStable();
        expect(text(element)).toContain('/opt/r9');
      },
    );

    it('reads a filter the reader selects at once after a refused pin', async () => {
      const fixture = await open(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      expectRecordsRequest().flush(refusedField('snapshot', 'no such snapshot'), BAD_REQUEST);
      await fixture.whenStable();

      select(element, 'Attention');
      const filtered = expectRecordsRequest();
      expect(severityOf(filtered)).toBe('Attention');
      filtered.flush(filteredPage(ATTENTION, 'Attention', 'r5'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r5');
      expect(text(element)).not.toContain('no such snapshot');
    });

    it('drops the rows of the filter before when the pin of a new filter is refused, and reads that filter on the tick', async () => {
      const fixture = await openWithRecords(ATTENTION, 'r1', 'c1');
      const element = fixture.nativeElement as HTMLElement;
      select(element, 'Attention');
      expectRecordsRequest().flush(refusedField('snapshot', 'no such snapshot'), BAD_REQUEST);
      await fixture.whenStable();
      expectNoReportRequest();
      expect(text(element)).toContain('no such snapshot');
      expect(text(element)).not.toContain('/opt/r1');
      expect(text(element)).not.toContain(OTHER_FILTER);

      ticks.next();
      expectReportRequest().flush(answer(createRecordsReport('Attention', NEWER)));
      const first = expectRecordsRequest();
      expect(severityOf(first)).toBe('Attention');
      expect(snapshotOf(first)).toBe(NEWER);
      first.flush(filteredPage(createRecordsReport('Attention', NEWER), 'Attention', 'r5'));
      await fixture.whenStable();
      expect(text(element)).not.toContain('no such snapshot');
      expect(text(element)).toContain('/opt/r5');
      expect(text(element)).toContain(NEWER_CAPTURE);
    });
  });

  describe('the texts', () => {
    const ZERO = { attention: 0, unreadable: 0, info: 0, ok: 0 };

    // Exits 4 and 5 can come without a row, and the counts are of the capture, not of the filter.
    it.each<[RecordsVerdict, string | undefined]>([
      ['Clean', undefined],
      ['Attention', undefined],
      ['Unreadable', undefined],
      ['Attention', 'Attention'],
    ])(
      'says "No records." under a reading read as %s whose counts are all zero, under the filter %s',
      async (verdict, severity) => {
        const empty = createRecordsReport(verdict, FIRST, { counts: ZERO });
        const fixture = await openWithRecords(empty, []);
        const element = fixture.nativeElement as HTMLElement;
        if (severity) {
          select(element, severity);
          expectRecordsRequest().flush(page(empty, []));
          await fixture.whenStable();
        }
        expect(text(element)).toContain('No records.');
        expect(text(element)).not.toContain('match this filter');
        expect(element.querySelector('table')).toBeNull();
      },
    );

    it('says that no records match the filter shown under a reading that has records', async () => {
      const fixture = await openWithRecords(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      select(element, 'Unreadable');
      await fixture.whenStable();
      // The rows shown are still the unfiltered ones.
      expect(text(element)).not.toContain('No records');
      expectRecordsRequest().flush(filteredPage(ATTENTION, 'Unreadable', []));
      await fixture.whenStable();
      expect(text(element)).toContain('No records match this filter.');
      expect(text(element)).not.toContain('No records.');

      select(element, '');
      expectRecordsRequest().flush(page(ATTENTION, 'r1'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r1');
      expect(text(element)).not.toContain('No records');
    });

    // An answer the service does not give: no row without a filter, under counts that are not zero. The line is of
    // the filter shown, and there is none for an empty page to be the doing of.
    it('does not say that a filter left no records under an empty page without a filter, whatever the counts', async () => {
      const fixture = await openWithRecords(ATTENTION, []);
      const element = fixture.nativeElement as HTMLElement;
      expect(text(element)).toContain('No records.');
      expect(text(element)).not.toContain('match this filter');
    });

    it('names the filter of an empty page while another filter is selected', async () => {
      const fixture = await openWithRecords(ATTENTION);
      const element = fixture.nativeElement as HTMLElement;
      select(element, 'Unreadable');
      expectRecordsRequest().flush(filteredPage(ATTENTION, 'Unreadable', []));
      await fixture.whenStable();
      expect(text(element)).toContain('No records match this filter.');

      // The selector shows the filter the service refused, and "this filter" would read as that one.
      select(element, 'Attention');
      expectRecordsRequest().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      expect(text(element)).toContain('No records match the unreadable filter.');
      expect(text(element)).not.toContain('No records match this filter.');
      expect(text(element)).toContain(OTHER_FILTER);

      ticks.next();
      expectRecordsRequest().flush(filteredPage(ATTENTION, 'Attention', 'r5'));
      await fixture.whenStable();
      expect(text(element)).toContain('/opt/r5');
      expect(text(element)).not.toContain('No records match');
    });

    it.each<[string, Report, string, string | undefined]>([
      [
        'a collection that timed out',
        TIMED_OUT,
        'Collection timed out. Records are unavailable.',
        'timed-out',
      ],
      [
        'a collection that failed',
        createUnavailableReport('Failed'),
        'Collection failed. Records are unavailable.',
        undefined,
      ],
      [
        'a usage error',
        createUnavailableReport('UsageError', { exitCode: 2 }),
        'The command reported a usage error. Records are unavailable.',
        undefined,
      ],
      [
        'a stream past the bound',
        createUnavailableReport('Malformed', { snapshotErrorCode: 'stream-too-large' }),
        `${STREAM_TOO_LARGE} Records are unavailable.`,
        'stream-too-large',
      ],
      [
        'a capture without its meta',
        createUnavailableReport('Malformed', { snapshotErrorCode: 'meta-missing' }),
        'The capture is malformed. Records are unavailable.',
        'meta-missing',
      ],
      [
        'a stream that is malformed',
        MALFORMED,
        'The capture is malformed. Records are unavailable.',
        'stream-malformed',
      ],
      ['no capture', NONE, NOT_COLLECTED, undefined],
      [
        'a kind the client does not know',
        { ...CLEAN, kind: 'matrix' },
        'This client does not recognize report kind “matrix”.',
        undefined,
      ],
      [
        'a kind every object inherits',
        { ...CLEAN, kind: 'constructor' },
        'This client does not recognize report kind “constructor”.',
        undefined,
      ],
      [
        'a reading without its counts',
        { ...CLEAN, counts: null },
        'Records are unavailable.',
        undefined,
      ],
      [
        'a reading without its snapshot',
        { ...CLEAN, snapshotId: null },
        'Records are unavailable.',
        undefined,
      ],
    ])('says of %s what it is, once, with its code', async (_name, report, line, code) => {
      const fixture = await open(report);
      const element = fixture.nativeElement as HTMLElement;
      // backend.verify() in afterEach fails on a records request.
      const lines = Array.from(element.querySelectorAll('p')).map((p) => p.textContent?.trim());
      expect(lines).toEqual([line]);
      expect(element.querySelector('.font-mono')?.textContent?.trim()).toBe(code);
    });

    it('says of a failure that did not time out that collection failed, whatever its code', async () => {
      const fixture = await open(
        createUnavailableReport('Failed', { snapshotErrorCode: 'stream-too-large' }),
      );
      expect(text(fixture.nativeElement as HTMLElement)).toContain(
        'Collection failed. Records are unavailable.',
      );
    });

    it('does not say of a capture that is not malformed that a stream is too large', async () => {
      const fixture = await open({ ...TEXT, snapshotErrorCode: 'stream-too-large' });
      expect(text(fixture.nativeElement as HTMLElement)).not.toContain(STREAM_TOO_LARGE);
    });

    it.each(['matrix', 'constructor'])(
      'shows neither the selector nor the output of a report of the kind %s',
      async (kind) => {
        const fixture = await open({ ...TEXT, kind });
        const element = fixture.nativeElement as HTMLElement;
        expect(element.querySelector('select')).toBeNull();
        expect(element.querySelector('pre')).toBeNull();
        expect(text(element)).toContain(`This client does not recognize report kind “${kind}”.`);
      },
    );

    it.each(['degraded', 'constructor', '__proto__'])(
      'shows the verdict %s as an unknown verdict with the token, and says nothing of its records',
      async (verdict) => {
        const fixture = await open(createRecordsReport('Clean', FIRST, { verdict }));
        const element = fixture.nativeElement as HTMLElement;
        // backend.verify() in afterEach fails on a records request: a verdict the client does not know is no reading.
        const label = element.querySelector('app-verdict-badge span');
        expect(label?.textContent).toBe(`Unknown verdict: ${verdict}`);
        expect(label?.className).toContain('border-slate-400');
        expect(label?.className).not.toContain('bg-emerald-100');
        expect(element.querySelector('p')).toBeNull();
        expect(element.querySelector('select')!.disabled).toBe(true);
      },
    );

    it.each<[string, Report, string]>([
      ['its output', { text: 'kept output' }, 'kept output'],
      ['an empty output', { text: '' }, 'The command wrote nothing to standard output.'],
      ['no output', {}, 'The output of this capture is not available'],
    ])(
      'says that a stream of a text report is past the bound, above %s',
      async (_name, changes, below) => {
        const { text: _text, ...report } = TEXT;
        const fixture = await open({
          ...report,
          verdict: 'Malformed',
          snapshotErrorCode: 'stream-too-large',
          ...changes,
        });
        const element = fixture.nativeElement as HTMLElement;
        const shownText = text(element);
        expect(shownText).toContain(STREAM_TOO_LARGE);
        expect(shownText).not.toContain('Records are unavailable');
        expect(shownText.indexOf(STREAM_TOO_LARGE)).toBeLessThan(shownText.indexOf(below));
        expect(badge(element)).toBe('Malformed');
        expect(element.querySelector('.font-mono')?.textContent?.trim()).toBe('stream-too-large');
      },
    );

    it('says that a text report was not collected, that a collected one wrote nothing, and that a damaged one has no output', async () => {
      const fixture = await open({ ...NONE, kind: 'Text' });
      const element = fixture.nativeElement as HTMLElement;
      expect(text(element)).toContain(NOT_COLLECTED);
      expect(text(element)).not.toContain('wrote nothing');
      expect(text(element)).toContain('never checked');

      ticks.next();
      expectReportRequest().flush(answer({ ...TEXT, text: '' }));
      await fixture.whenStable();
      expect(text(element)).toContain('The command wrote nothing to standard output.');
      expect(text(element)).toContain('ai-tools-admin 1.42.0');
      expect(text(element)).not.toContain(NOT_COLLECTED);

      // A capture whose meta or output is lost has an id and no text: its output is not available, which is not empty.
      ticks.next();
      const { text: _text, ...lost } = TEXT;
      expectReportRequest().flush(
        answer({
          ...lost,
          verdict: 'Malformed',
          snapshotErrorCode: 'meta-missing',
          snapshotId: NEWER,
        }),
      );
      await fixture.whenStable();
      expect(text(element)).toContain('The output of this capture is not available');
      expect(text(element)).not.toContain('wrote nothing');
      expect(text(element)).not.toContain(NOT_COLLECTED);
      expect(text(element)).not.toContain(STREAM_TOO_LARGE);
    });
  });
});

@Component({
  imports: [RouterOutlet, SignOut],
  template: '<header><app-sign-out /></header><router-outlet />',
})
class Shell {}

@Component({ template: 'the key page' })
class KeyPage {}

/**
 * The page under the platform's interceptor, which ends a page's requests when a sign-out starts and sends none
 * while the sign-out waits for its answer. A request ended so calls neither of its handlers.
 */
describe('ReportPage, when a sign-out ends its reads', () => {
  let backend: HttpTestingController;
  let ticks: Subject<void>;
  let fixture: ComponentFixture<Shell>;
  let element: HTMLElement;

  beforeEach(async () => {
    ticks = new Subject<void>();
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      imports: [Shell],
      providers: [
        provideRouter(
          [
            { path: 'report/:name', component: ReportPage },
            { path: 'sign-in', component: KeyPage },
          ],
          withComponentInputBinding(),
        ),
        provideHttpClient(withInterceptors([errorInterceptor])),
        provideHttpClientTesting(),
        { provide: REFRESH, useValue: ticks },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(Shell);
    element = fixture.nativeElement as HTMLElement;
    await TestBed.inject(Router).navigateByUrl('/report/layout');
    await fixture.whenStable();
    backend.expectOne('/api/reports/layout').flush(answer(ATTENTION));
    expectRecordsRequest().flush(page(ATTENTION, 'r1', 'c1'));
    await fixture.whenStable();
  });

  afterEach(() => backend.verify());

  const isRecords = (request: { url: string }) => request.url === '/api/reports/layout/records';
  const expectRecordsRequest = () => backend.expectOne(isRecords);
  const none = () => {
    backend.expectNone(isRecords);
    backend.expectNone('/api/reports/layout');
  };
  const signOut = () => element.querySelector<HTMLButtonElement>('header button')!.click();
  const session = () => backend.expectOne('/api/session');

  it('sends the first page of a filter again on the tick after a sign-out the service refused, and nothing while it waits', async () => {
    const control = element.querySelector('select')!;
    control.value = 'Attention';
    control.dispatchEvent(new Event('change'));
    const filtered = expectRecordsRequest();

    signOut();
    expect(filtered.cancelled).toBe(true);
    const leaving = session();
    ticks.next();
    none();

    leaving.flush(FORBIDDEN, { status: 403, statusText: 'Forbidden' });
    await fixture.whenStable();
    none();
    // The read ended without an answer: it was not refused, and the quota's line does not show.
    expect(element.textContent).not.toContain(THROTTLED);
    expect(element.textContent).toContain(OTHER_FILTER);

    ticks.next();
    backend.expectNone('/api/reports/layout');
    const again = expectRecordsRequest();
    expect(again.request.params.get('severity')).toBe('Attention');
    expect(again.request.params.get('cursor')).toBeNull();
    again.flush(filteredPage(ATTENTION, 'Attention', 'r5', 'c5'));
    await fixture.whenStable();
    expect(element.textContent).toContain('/opt/r5');
    expect(element.textContent).not.toContain(OTHER_FILTER);
    expect(
      Array.from(element.querySelectorAll('button')).find((b) => b.textContent?.trim() === 'Next')
        ?.disabled,
    ).toBe(false);

    // The tick after it reads the report as every tick does.
    ticks.next();
    backend.expectNone(isRecords);
    backend.expectOne('/api/reports/layout').flush(answer(ATTENTION));
  });

  it('stays on the report under the busy notice when the interceptor sees the 503 of a busy service', async () => {
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate');
    ticks.next();
    backend.expectOne('/api/reports/layout').flush(BUSY, UNAVAILABLE);
    await fixture.whenStable();
    expect(navigate).not.toHaveBeenCalled();
    expect(element.textContent).toContain(SERVICE_BUSY);
    expect(element.textContent).toContain('/opt/r1');
  });

  it('opens the error page for a 503 that is not a busy service', async () => {
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    ticks.next();
    backend
      .expectOne('/api/reports/layout')
      .flush(
        { responseStatus: { errorCode: 'SnapshotUnavailable', message: 'no snapshot' } },
        UNAVAILABLE,
      );
    await fixture.whenStable();
    expect(navigate).toHaveBeenCalledWith(['/error', 503], { skipLocationChange: true });
    expect(element.textContent).not.toContain(SERVICE_BUSY);
  });

  it('sends a page that was due again before the sign-out on the tick after it, still under the quota line', async () => {
    Array.from(element.querySelectorAll('button'))
      .find((b) => b.textContent?.trim() === 'Next')!
      .click();
    expectRecordsRequest().flush(QUOTA, TOO_MANY);
    await fixture.whenStable();

    signOut();
    const leaving = session();
    ticks.next();
    none();
    leaving.flush(FORBIDDEN, { status: 403, statusText: 'Forbidden' });
    await fixture.whenStable();
    expect(element.textContent).toContain(THROTTLED);

    ticks.next();
    const again = expectRecordsRequest();
    expect(again.request.params.get('cursor')).toBe('c1');
    again.flush(page(ATTENTION, 'r2'));
    await fixture.whenStable();
    expect(element.textContent).not.toContain(THROTTLED);
    expect(element.textContent).toContain('page 2');
  });

  it('reads the report on the tick after a sign-out the service refused, when no page was on its way', async () => {
    signOut();
    const leaving = session();
    ticks.next();
    none();
    leaving.flush(FORBIDDEN, { status: 403, statusText: 'Forbidden' });
    await fixture.whenStable();

    ticks.next();
    backend.expectNone(isRecords);
    backend.expectOne('/api/reports/layout').flush(answer(ATTENTION));
    await fixture.whenStable();
    expect(element.textContent).toContain('/opt/r1');
  });

  it('says that records reload on the next refresh after a sign-out ended a first page, and that they are loading once the tick sends it', async () => {
    ticks.next();
    backend.expectOne('/api/reports/layout').flush(answer(createRecordsReport('Attention', NEWER)));
    const first = expectRecordsRequest();
    await fixture.whenStable();
    expect(element.textContent).toContain('Loading records…');

    signOut();
    expect(first.cancelled).toBe(true);
    session().flush(FORBIDDEN, { status: 403, statusText: 'Forbidden' });
    await fixture.whenStable();
    expect(element.textContent).not.toContain('Loading');
    expect(element.textContent).toContain(RELOAD);

    ticks.next();
    const again = expectRecordsRequest();
    expect(again.request.params.get('snapshot')).toBe(NEWER);
    await fixture.whenStable();
    expect(element.textContent).toContain('Loading records…');
    expect(element.textContent).not.toContain(RELOAD);

    // The page is on its way as any first page is: the tick after it reads the report and leaves it to finish.
    ticks.next();
    backend.expectNone(isRecords);
    backend.expectOne('/api/reports/layout').flush(answer(createRecordsReport('Attention', NEWER)));
    expect(again.cancelled).toBe(false);
    again.flush(page(createRecordsReport('Attention', NEWER), 'r9'));
    await fixture.whenStable();
    expect(element.textContent).toContain('/opt/r9');
  });

  it('sends no read once the key page is open', async () => {
    const control = element.querySelector('select')!;
    control.value = 'Attention';
    control.dispatchEvent(new Event('change'));
    const filtered = expectRecordsRequest();

    signOut();
    expect(filtered.cancelled).toBe(true);
    session().flush({ result: {} });
    await fixture.whenStable();
    expect(TestBed.inject(Router).url).toBe('/sign-in');
    expect(element.textContent).toContain('the key page');

    ticks.next();
    none();
  });
});
