import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { REFRESH, THROTTLED } from '@dagnodes/atr-web-platform';
import { Subject } from 'rxjs';
import { ReportPage } from './report';

const QUOTA = { responseStatus: { errorCode: 'QuotaExceeded', message: 'quota' } };
const FIRST = '20261105T120000Z';
const NEWER = '20261105T121500Z';
const NOT_COLLECTED = 'This report has not been collected yet.';
const NONE = { report: { name: 'layout', kind: 'records', verdict: 'notCollected', stale: false } };

function detail(snapshotId = FIRST, verdict = 'attention') {
  return { report: { name: 'layout', kind: 'records', verdict, stale: false, snapshotId } };
}

function page(recordId: string, nextCursor?: string, snapshotId = FIRST) {
  return {
    result: {
      report: detail(snapshotId).report,
      items: [
        {
          recordId,
          severity: 'attention',
          finding: 'mode-drift',
          subjectType: 'file',
          code: 'MSG-A7Z4',
          observedAt: '2026-11-05T12:00:04Z',
          item: [],
          subject: { text: '/opt/' + recordId },
          detail: 'drift',
        },
      ],
      limit: 50,
      hasMore: nextCursor !== undefined,
      ...(nextCursor ? { nextCursor } : {}),
    },
  };
}

describe('ReportPage', () => {
  let backend: HttpTestingController;
  let ticks: Subject<void>;

  /** Opens the page on `layout`; `answered` false leaves its first read of the report for the test to answer. */
  async function open(answered = true) {
    ticks = new Subject<void>();
    TestBed.configureTestingModule({
      imports: [ReportPage],
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: REFRESH, useValue: ticks },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(ReportPage);
    fixture.componentRef.setInput('name', 'layout');
    await fixture.whenStable();
    if (answered) {
      backend.expectOne('/api/reports/layout').flush({ result: detail() });
      await fixture.whenStable();
    }
    return fixture;
  }

  const reports = () => backend.expectOne('/api/reports/layout');
  const records = () =>
    backend.expectOne((request) => request.url === '/api/reports/layout/records');
  const cursorOf = (request: TestRequest) => request.request.params.get('cursor');
  const snapshotOf = (request: TestRequest) => request.request.params.get('snapshot');
  const text = (element: HTMLElement) => element.textContent ?? '';
  const button = (element: HTMLElement, label: string) =>
    Array.from(element.querySelectorAll('button')).find((b) => b.textContent?.trim() === label)!;

  afterEach(() => backend.verify());

  it('walks forward and back with the cursors of the pages it showed', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    const first = records();
    expect(cursorOf(first)).toBeNull();
    expect(snapshotOf(first)).toBe(FIRST);
    expect(first.request.params.get('limit')).toBe('50');
    first.flush(page('r1', 'c1'));
    await fixture.whenStable();
    expect(text(element)).toContain('/opt/r1');
    expect(button(element, 'Previous').disabled).toBe(true);

    button(element, 'Next').click();
    const second = records();
    expect(cursorOf(second)).toBe('c1');
    second.flush(page('r2'));
    await fixture.whenStable();
    expect(text(element)).toContain('page 2');
    expect(button(element, 'Next').disabled).toBe(true);

    button(element, 'Previous').click();
    const back = records();
    expect(cursorOf(back)).toBeNull();
    expect(snapshotOf(back)).toBe(FIRST);
    back.flush(page('r1', 'c1'));
    await fixture.whenStable();
    expect(text(element)).toContain('page 1');
  });

  it.each([
    [410, { errorCode: 'CursorExpired' }],
    [
      400,
      {
        errorCode: 'ValidationException',
        errors: [{ errorCode: 'InvalidCursor', fieldName: 'cursor', message: 'x' }],
      },
    ],
    [
      400,
      {
        errorCode: 'ValidationException',
        errors: [{ errorCode: 'InvalidSnapshot', fieldName: 'snapshot', message: 'x' }],
      },
    ],
  ])(
    'restarts at the first page when a cursor is refused with %i',
    async (status, responseStatus) => {
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      records().flush(page('r1', 'c1'));
      await fixture.whenStable();

      button(element, 'Next').click();
      records().flush({ responseStatus }, { status, statusText: 'refused' });
      await fixture.whenStable();
      reports().flush({ result: detail(NEWER) });
      await fixture.whenStable();

      const restart = records();
      expect(cursorOf(restart)).toBeNull();
      expect(snapshotOf(restart)).toBe(NEWER);
      restart.flush(page('r9', 'c9', NEWER));
      await fixture.whenStable();
      expect(text(element)).toContain('A newer snapshot replaced');
      expect(text(element)).toContain('page 1');
      expect(text(element)).toContain('/opt/r9');
    },
  );

  it('sends the severity filter on the first page and lets the cursor carry it after', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(page('r1'));
    await fixture.whenStable();

    const select = element.querySelector('select')!;
    select.value = 'unreadable';
    select.dispatchEvent(new Event('change'));
    const filtered = records();
    expect(filtered.request.params.get('severity')).toBe('unreadable');
    expect(snapshotOf(filtered)).toBe(FIRST);
    filtered.flush(page('r5', 'c5'));
    await fixture.whenStable();

    button(element, 'Next').click();
    const next = records();
    expect(next.request.params.get('severity')).toBeNull();
    expect(cursorOf(next)).toBe('c5');
    next.flush(page('r6'));
  });

  it('reads the report again on a refresh and keeps the walk on its snapshot', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(page('r1', 'c1'));
    await fixture.whenStable();
    button(element, 'Next').click();
    records().flush(page('r2'));
    await fixture.whenStable();

    ticks.next();
    reports().flush({ result: detail() });
    await fixture.whenStable();
    // backend.verify() in afterEach fails on a records request the refresh would have made.
    expect(text(element)).toContain('page 2');
    expect(text(element)).toContain('/opt/r2');
  });

  it('shows a newer snapshot from a refresh once its first page arrives', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(page('r1', 'c1'));
    await fixture.whenStable();
    button(element, 'Next').click();
    records().flush(page('r2'));
    await fixture.whenStable();

    ticks.next();
    reports().flush({ result: detail(NEWER, 'clean') });
    await fixture.whenStable();
    expect(text(element)).toContain('/opt/r2');
    expect(element.querySelector('app-verdict-badge')?.textContent).toContain('Needs attention');

    const restart = records();
    expect(snapshotOf(restart)).toBe(NEWER);
    expect(cursorOf(restart)).toBeNull();
    restart.flush(page('r9', undefined, NEWER));
    await fixture.whenStable();
    expect(text(element)).toContain('/opt/r9');
    expect(text(element)).toContain('page 1');
    expect(text(element)).toContain('A newer snapshot replaced');
    expect(element.querySelector('app-verdict-badge')?.textContent).toContain('Clean');
  });

  it('keeps the page shown under a notice when the next page is refused with a 429, and reads that page again on the next refresh', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(page('r1', 'c1'));
    await fixture.whenStable();

    button(element, 'Next').click();
    records().flush(QUOTA, { status: 429, statusText: 'Too Many Requests' });
    await fixture.whenStable();
    expect(text(element)).toContain(THROTTLED);
    expect(text(element)).toContain('page 1');
    expect(text(element)).toContain('/opt/r1');

    // One request for the tick: the refused page, with its cursor and its snapshot, and not the report as well.
    ticks.next();
    const again = records();
    expect(cursorOf(again)).toBe('c1');
    expect(snapshotOf(again)).toBe(FIRST);
    // The notice stays while the read is on its way again: the service has not answered it yet.
    await fixture.whenStable();
    expect(text(element)).toContain(THROTTLED);
    again.flush(page('r2'));
    await fixture.whenStable();
    expect(text(element)).not.toContain(THROTTLED);
    expect(text(element)).toContain('page 2');
    expect(text(element)).toContain('/opt/r2');

    // The tick after it reads the report as every tick does.
    ticks.next();
    reports().flush({ result: detail() });
    await fixture.whenStable();
    expect(text(element)).toContain('page 2');
  });

  it('says that the service limits the key when its first page is refused with a 429, and recovers', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(QUOTA, { status: 429, statusText: 'Too Many Requests' });
    await fixture.whenStable();
    expect(text(element)).toContain(THROTTLED);
    expect(text(element)).not.toContain('Loading');

    ticks.next();
    records().flush(page('r1'));
    await fixture.whenStable();
    expect(text(element)).not.toContain(THROTTLED);
    expect(text(element)).toContain('/opt/r1');
  });

  it('keeps the report shown when a refresh is refused with a 429, and reads it again on the next', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(page('r1'));
    await fixture.whenStable();

    ticks.next();
    reports().flush(QUOTA, { status: 429, statusText: 'Too Many Requests' });
    await fixture.whenStable();
    expect(text(element)).toContain(THROTTLED);
    expect(text(element)).toContain('/opt/r1');

    ticks.next();
    reports().flush({ result: detail() });
    await fixture.whenStable();
    expect(text(element)).not.toContain(THROTTLED);
    expect(text(element)).toContain('/opt/r1');
  });

  it('drops a refused page when the reader asks for another', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(page('r1', 'c1'));
    await fixture.whenStable();
    button(element, 'Next').click();
    records().flush(QUOTA, { status: 429, statusText: 'Too Many Requests' });
    await fixture.whenStable();

    const select = element.querySelector('select')!;
    select.value = 'unreadable';
    select.dispatchEvent(new Event('change'));
    const filtered = records();
    expect(cursorOf(filtered)).toBeNull();
    await fixture.whenStable();
    expect(text(element)).not.toContain(THROTTLED);

    // A tick while the filter's page is on its way reads the report: the refused page is not sent again, and
    // the request for the filter's page is not ended for it.
    ticks.next();
    reports().flush({ result: detail() });
    await fixture.whenStable();
    expect(filtered.cancelled).toBe(false);
    filtered.flush(page('r5'));
    await fixture.whenStable();
    expect(text(element)).toContain('/opt/r5');
  });

  it('disables the walk while the first page of a newly selected filter is on its way', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(page('r1', 'c1'));
    await fixture.whenStable();
    expect(button(element, 'Next').disabled).toBe(false);

    const select = element.querySelector('select')!;
    select.value = 'unreadable';
    select.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    // The page shown is still the unfiltered one, whose cursor would walk it under the new filter's name, and
    // a line says whose records they are for as long as the new filter's page is on its way.
    expect(button(element, 'Next').disabled).toBe(true);
    expect(text(element)).toContain('/opt/r1');
    expect(text(element)).toContain('those of the filter before');

    records().flush(page('r5', 'c5'));
    await fixture.whenStable();
    expect(button(element, 'Next').disabled).toBe(false);
    expect(text(element)).not.toContain('those of the filter before');
  });

  it('keeps the walk disabled while a newly selected filter is refused with a 429, and reads that filter on the next refresh', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(page('r1', 'c1'));
    await fixture.whenStable();

    const select = element.querySelector('select')!;
    select.value = 'unreadable';
    select.dispatchEvent(new Event('change'));
    records().flush(QUOTA, { status: 429, statusText: 'Too Many Requests' });
    await fixture.whenStable();
    expect(text(element)).toContain(THROTTLED);
    expect(text(element)).toContain('those of the filter before');
    expect(text(element)).toContain('/opt/r1');
    expect(button(element, 'Next').disabled).toBe(true);

    // The cursor of the page shown belongs to the unfiltered walk: no request leaves with it.
    button(element, 'Next').click();
    backend.expectNone((request) => request.url === '/api/reports/layout/records');

    ticks.next();
    const again = records();
    expect(again.request.params.get('severity')).toBe('unreadable');
    expect(cursorOf(again)).toBeNull();
    again.flush(page('r5', 'c5'));
    await fixture.whenStable();
    expect(text(element)).not.toContain(THROTTLED);
    expect(text(element)).not.toContain('those of the filter before');
    expect(text(element)).toContain('/opt/r5');
    expect(button(element, 'Next').disabled).toBe(false);

    button(element, 'Next').click();
    const next = records();
    expect(cursorOf(next)).toBe('c5');
    next.flush(page('r6'));
  });

  it('still restarts the walk after a refused cursor when the read that restarts it is refused with a 429', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(page('r1', 'c1'));
    await fixture.whenStable();

    button(element, 'Next').click();
    records().flush(
      { responseStatus: { errorCode: 'CursorExpired' } },
      { status: 410, statusText: 'Gone' },
    );
    await fixture.whenStable();
    reports().flush(QUOTA, { status: 429, statusText: 'Too Many Requests' });
    await fixture.whenStable();
    expect(text(element)).toContain(THROTTLED);

    // The snapshot is the one shown, so a read without the restart would leave the refused walk in place.
    ticks.next();
    reports().flush({ result: detail() });
    await fixture.whenStable();
    const restart = records();
    expect(cursorOf(restart)).toBeNull();
    expect(snapshotOf(restart)).toBe(FIRST);
    restart.flush(page('r1', 'c1'));
    await fixture.whenStable();
    expect(text(element)).not.toContain(THROTTLED);
    expect(text(element)).toContain('A newer snapshot replaced');
    expect(text(element)).toContain('page 1');
  });

  it('says that the service limits the key when its first read of the report is refused with a 429, and recovers', async () => {
    const fixture = await open(false);
    const element = fixture.nativeElement as HTMLElement;
    reports().flush(QUOTA, { status: 429, statusText: 'Too Many Requests' });
    await fixture.whenStable();
    expect(text(element)).toContain(THROTTLED);
    expect(text(element)).not.toContain('Loading');

    ticks.next();
    reports().flush({ result: detail() });
    await fixture.whenStable();
    records().flush(page('r1'));
    await fixture.whenStable();
    expect(text(element)).not.toContain(THROTTLED);
    expect(text(element)).toContain('/opt/r1');
  });

  it('drops the notice when the read that was refused with a 429 is answered with another refusal', async () => {
    const fixture = await open(false);
    const element = fixture.nativeElement as HTMLElement;
    reports().flush(QUOTA, { status: 429, statusText: 'Too Many Requests' });
    await fixture.whenStable();
    expect(text(element)).toContain(THROTTLED);

    ticks.next();
    reports().flush(
      { responseStatus: { errorCode: 'NotFound', message: 'x' } },
      { status: 404, statusText: 'Not Found' },
    );
    await fixture.whenStable();
    expect(text(element)).toContain('No report has this name.');
    expect(text(element)).not.toContain(THROTTLED);
  });

  it('keeps the notice while a refused page waits, though a refresh of the report is answered in between', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(page('r1', 'c1'));
    await fixture.whenStable();

    ticks.next();
    const refresh = reports();
    button(element, 'Next').click();
    records().flush(QUOTA, { status: 429, statusText: 'Too Many Requests' });
    await fixture.whenStable();
    refresh.flush({ result: detail() });
    await fixture.whenStable();
    expect(text(element)).toContain(THROTTLED);
    expect(text(element)).toContain('page 1');

    ticks.next();
    const again = records();
    expect(cursorOf(again)).toBe('c1');
    again.flush(page('r2'));
    await fixture.whenStable();
    expect(text(element)).not.toContain(THROTTLED);
    expect(text(element)).toContain('page 2');
  });

  it('sends the refused page again, not the refresh, when a refresh of the report is refused after it', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(page('r1', 'c1'));
    await fixture.whenStable();

    ticks.next();
    const refresh = reports();
    button(element, 'Next').click();
    records().flush(QUOTA, { status: 429, statusText: 'Too Many Requests' });
    await fixture.whenStable();
    refresh.flush(QUOTA, { status: 429, statusText: 'Too Many Requests' });
    await fixture.whenStable();
    expect(text(element)).toContain(THROTTLED);

    ticks.next();
    const again = records();
    expect(cursorOf(again)).toBe('c1');
    again.flush(page('r2'));
    await fixture.whenStable();
    expect(text(element)).not.toContain(THROTTLED);
    expect(text(element)).toContain('page 2');
  });

  it('drops a refused page once a refresh says the report has no snapshot, and does not bring it back', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(page('r1', 'c1'));
    await fixture.whenStable();

    ticks.next();
    const refresh = reports();
    button(element, 'Next').click();
    records().flush(QUOTA, { status: 429, statusText: 'Too Many Requests' });
    await fixture.whenStable();
    refresh.flush({ result: NONE });
    await fixture.whenStable();
    expect(text(element)).toContain(NOT_COLLECTED);
    expect(text(element)).not.toContain('/opt/r1');
    expect(text(element)).not.toContain(THROTTLED);

    // The tick reads the report, not the page of the snapshot the report no longer names.
    ticks.next();
    backend.expectNone((request) => request.url === '/api/reports/layout/records');
    reports().flush({ result: NONE });
    await fixture.whenStable();
    expect(text(element)).toContain(NOT_COLLECTED);
    expect(text(element)).not.toContain('/opt/');
  });

  it('drops a refused page once a refresh names a newer snapshot, and reads that snapshot instead', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(page('r1', 'c1'));
    await fixture.whenStable();

    ticks.next();
    const refresh = reports();
    button(element, 'Next').click();
    records().flush(QUOTA, { status: 429, statusText: 'Too Many Requests' });
    await fixture.whenStable();
    refresh.flush({ result: detail(NEWER, 'clean') });
    const first = records();
    expect(snapshotOf(first)).toBe(NEWER);
    expect(cursorOf(first)).toBeNull();
    first.flush(page('r9', undefined, NEWER));
    await fixture.whenStable();
    expect(text(element)).toContain('/opt/r9');
    expect(text(element)).not.toContain(THROTTLED);

    ticks.next();
    backend.expectNone((request) => request.url === '/api/reports/layout/records');
    reports().flush({ result: detail(NEWER, 'clean') });
    await fixture.whenStable();
    expect(text(element)).toContain('/opt/r9');
  });

  it('leaves a resent page that is slower than a tick to finish, and sends nothing on that tick', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(page('r1', 'c1'));
    await fixture.whenStable();
    button(element, 'Next').click();
    records().flush(QUOTA, { status: 429, statusText: 'Too Many Requests' });
    await fixture.whenStable();

    ticks.next();
    const again = records();
    ticks.next();
    backend.expectNone((request) => request.url === '/api/reports/layout/records');
    backend.expectNone('/api/reports/layout');
    expect(again.cancelled).toBe(false);
    again.flush(page('r2'));
    await fixture.whenStable();
    expect(text(element)).not.toContain(THROTTLED);
    expect(text(element)).toContain('page 2');
    expect(text(element)).toContain('/opt/r2');
  });

  it('leaves a resent read of the report that is slower than a tick to finish, and sends nothing on that tick', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(page('r1'));
    await fixture.whenStable();
    ticks.next();
    reports().flush(QUOTA, { status: 429, statusText: 'Too Many Requests' });
    await fixture.whenStable();

    ticks.next();
    const again = reports();
    ticks.next();
    backend.expectNone('/api/reports/layout');
    backend.expectNone((request) => request.url === '/api/reports/layout/records');
    expect(again.cancelled).toBe(false);
    again.flush({ result: detail() });
    await fixture.whenStable();
    expect(text(element)).not.toContain(THROTTLED);
    expect(text(element)).toContain('/opt/r1');
  });

  it('cancels the records request in flight when the route opens another report', async () => {
    const fixture = await open();
    const pending = records();
    fixture.componentRef.setInput('name', 'assets');
    await fixture.whenStable();
    expect(pending.cancelled).toBe(true);
    backend.expectOne('/api/reports/assets').flush({
      result: {
        report: { name: 'assets', kind: 'records', verdict: 'notCollected', stale: false },
      },
    });
    await fixture.whenStable();
    expect(text(fixture.nativeElement as HTMLElement)).toContain(NOT_COLLECTED);
  });

  it('waits for the first capture of the report before it reads records, and reads that capture with the filter', async () => {
    const fixture = await open(false);
    const element = fixture.nativeElement as HTMLElement;
    reports().flush({ result: NONE });
    await fixture.whenStable();
    const select = element.querySelector('select')!;
    expect(select.disabled).toBe(true);
    expect(text(element)).toContain(NOT_COLLECTED);

    // A change the disabled control would not send, as a script could: it reads nothing without the report's
    // snapshot, so no page of a capture the report shown does not name is shown beside it.
    select.value = 'attention';
    select.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    backend.expectNone((request) => request.url === '/api/reports/layout/records');

    // The first capture is published between the report read and the next tick.
    ticks.next();
    reports().flush({ result: detail(FIRST) });
    const first = records();
    expect(snapshotOf(first)).toBe(FIRST);
    expect(first.request.params.get('severity')).toBe('attention');
    first.flush(page('r1'));
    await fixture.whenStable();
    expect(select.disabled).toBe(false);
    expect(text(element)).toContain('/opt/r1');
    expect(text(element)).not.toContain(NOT_COLLECTED);
  });

  it('says that a text report was not collected, that a collected one wrote nothing, and that a damaged one has no output', async () => {
    const fixture = await open(false);
    const element = fixture.nativeElement as HTMLElement;
    reports().flush({
      result: { report: { name: 'layout', kind: 'text', verdict: 'notCollected', stale: false } },
    });
    await fixture.whenStable();
    expect(text(element)).toContain(NOT_COLLECTED);
    expect(text(element)).not.toContain('wrote nothing');
    expect(text(element)).toContain('never checked');

    ticks.next();
    reports().flush({
      result: {
        report: {
          name: 'layout',
          kind: 'text',
          verdict: 'clean',
          stale: false,
          snapshotId: FIRST,
          atrVersion: 'ai-tools-admin 1.42.0',
          text: '',
        },
      },
    });
    await fixture.whenStable();
    expect(text(element)).toContain('The command wrote nothing to standard output.');
    expect(text(element)).toContain('ai-tools-admin 1.42.0');
    expect(text(element)).not.toContain(NOT_COLLECTED);

    // A capture whose meta or output is lost has an id and no text: its output is not available, which is not empty.
    ticks.next();
    reports().flush({
      result: {
        report: {
          name: 'layout',
          kind: 'text',
          verdict: 'malformed',
          snapshotErrorCode: 'meta-missing',
          stale: false,
          snapshotId: NEWER,
        },
      },
    });
    await fixture.whenStable();
    expect(text(element)).toContain('The output of this capture is not available');
    expect(text(element)).not.toContain('wrote nothing');
    expect(text(element)).not.toContain(NOT_COLLECTED);
  });

  it('does not restart the walk for an error envelope under a 200 that names the cursor', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(page('r1', 'c1'));
    await fixture.whenStable();

    button(element, 'Next').click();
    records().flush({
      responseStatus: {
        errorCode: 'ValidationException',
        errors: [{ errorCode: 'InvalidCursor', fieldName: 'cursor', message: 'x' }],
      },
    });
    await fixture.whenStable();
    backend.expectNone('/api/reports/layout');
    expect(text(element)).toContain('page 1');
    expect(text(element)).toContain('/opt/r1');
    expect(text(element)).not.toContain('A newer snapshot replaced');
  });

  it('offers every severity once, after all, in the order of their weight', async () => {
    const fixture = await open();
    records().flush(page('r1'));
    await fixture.whenStable();
    const options = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('select option'),
    ) as HTMLOptionElement[];
    expect(options.map((option) => option.value)).toEqual([
      '',
      'attention',
      'unreadable',
      'info',
      'ok',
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
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      records().flush(page('r1', 'c1'));
      await fixture.whenStable();
      const select = element.querySelector('select')!;
      select.value = 'unreadable';
      select.dispatchEvent(new Event('change'));
      records().flush(page('r5', 'c5'));
      await fixture.whenStable();

      select.add(new Option(value, value));
      select.value = value;
      expect(select.value).toBe(value);
      select.dispatchEvent(new Event('change'));
      await fixture.whenStable();
      // backend.verify() in afterEach fails on a records request this change would send.
      expect(select.value).toBe('unreadable');
      expect(text(element)).toContain('/opt/r5');
      expect(text(element)).not.toContain('filter before this one');
      expect(button(element, 'Next').disabled).toBe(false);

      button(element, 'Next').click();
      const next = records();
      expect(cursorOf(next)).toBe('c5');
      next.flush(page('r6'));
    },
  );

  // A value that none of the element's options has leaves the element without a selection, and its value reads as
  // the empty string, which is the option "all".
  it('sends nothing and keeps the filter selected when the selector is left without a selection', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    records().flush(page('r1', 'c1'));
    await fixture.whenStable();
    const select = element.querySelector('select')!;
    select.value = 'unreadable';
    select.dispatchEvent(new Event('change'));
    records().flush(page('r5', 'c5'));
    await fixture.whenStable();

    select.value = 'critical';
    expect(select.selectedIndex).toBe(-1);
    expect(select.value).toBe('');
    select.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    // backend.verify() in afterEach fails on the unfiltered request this change would send.
    expect(select.value).toBe('unreadable');
    expect(text(element)).toContain('/opt/r5');
    expect(text(element)).not.toContain('filter before this one');

    select.selectedIndex = 0;
    select.dispatchEvent(new Event('change'));
    const all = records();
    expect(all.request.params.get('severity')).toBeNull();
    all.flush(page('r1', 'c1'));
  });

  it.each(['degraded', 'constructor', '__proto__'])(
    'shows the verdict %s as an unknown verdict with the token, not as Clean and not empty',
    async (verdict) => {
      const fixture = await open(false);
      reports().flush({ result: detail(FIRST, verdict) });
      await fixture.whenStable();
      records().flush(page('r1'));
      await fixture.whenStable();
      const badge = (fixture.nativeElement as HTMLElement).querySelector('app-verdict-badge span');
      expect(badge?.textContent).toBe(`Unknown verdict: ${verdict}`);
      expect(badge?.className).toContain('border-slate-400');
      expect(badge?.className).not.toContain('bg-emerald-100');
    },
  );
});
