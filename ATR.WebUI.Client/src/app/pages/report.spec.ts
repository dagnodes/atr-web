import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { ReportPage } from './report';

const detail = { report: { name: 'layout', kind: 'records', verdict: 'attention', stale: false } };

function page(recordId: string, nextCursor?: string) {
  return {
    result: {
      snapshotId: '20261105T120000Z',
      report: detail.report,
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

  async function open() {
    TestBed.configureTestingModule({
      imports: [ReportPage],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    backend = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(ReportPage);
    fixture.componentRef.setInput('name', 'layout');
    await fixture.whenStable();
    backend.expectOne('/api/reports/layout').flush({ result: detail });
    await fixture.whenStable();
    return fixture;
  }

  const records = () =>
    backend.expectOne((request) => request.url === '/api/reports/layout/records');
  const cursorOf = (request: TestRequest) => request.request.params.get('cursor');
  const text = (element: HTMLElement) => element.textContent ?? '';
  const button = (element: HTMLElement, label: string) =>
    Array.from(element.querySelectorAll('button')).find((b) => b.textContent?.trim() === label)!;

  afterEach(() => backend.verify());

  it('walks forward and back with the cursors of the pages it showed', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    const first = records();
    expect(cursorOf(first)).toBeNull();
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

      const restart = records();
      expect(cursorOf(restart)).toBeNull();
      restart.flush(page('r9', 'c9'));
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
    filtered.flush(page('r5', 'c5'));
    await fixture.whenStable();

    button(element, 'Next').click();
    const next = records();
    expect(next.request.params.get('severity')).toBeNull();
    expect(cursorOf(next)).toBe('c5');
    next.flush(page('r6'));
  });
});
