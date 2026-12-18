import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { Subject } from 'rxjs';
import { THROTTLED } from '../core/api-error';
import { REFRESH } from '../shared/refresh';
import { OverviewPage } from './overview';

const QUOTA = { responseStatus: { errorCode: 'QuotaExceeded', message: 'quota' } };

function overview(verdict: string) {
  return {
    result: {
      reports: [
        {
          name: 'layout',
          kind: 'records',
          snapshotId: '20261105T120000Z',
          collectedAt: '2026-11-05T12:00:00Z',
          atrVersion: 'ai-tools-admin 1.2.3',
          verdict,
          stale: false,
        },
      ],
    },
  };
}

describe('OverviewPage', () => {
  let backend: HttpTestingController;
  let ticks: Subject<void>;

  async function open() {
    ticks = new Subject<void>();
    TestBed.configureTestingModule({
      imports: [OverviewPage],
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: REFRESH, useValue: ticks },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(OverviewPage);
    await fixture.whenStable();
    return fixture;
  }

  const read = () => backend.expectOne('/api/overview');
  const text = (element: HTMLElement) => element.textContent ?? '';

  afterEach(() => backend.verify());

  it('reads the overview again on a refresh', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    read().flush(overview('clean'));
    await fixture.whenStable();
    expect(text(element)).toContain('Clean');

    ticks.next();
    read().flush(overview('attention'));
    await fixture.whenStable();
    expect(text(element)).toContain('Needs attention');
    expect(text(element)).not.toContain(THROTTLED);
  });

  it('keeps its tiles under a notice while the service limits the key, and reads again on the next refresh', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    read().flush(overview('clean'));
    await fixture.whenStable();

    ticks.next();
    read().flush(QUOTA, { status: 429, statusText: 'Too Many Requests' });
    await fixture.whenStable();
    expect(text(element)).toContain(THROTTLED);
    expect(text(element)).toContain('Clean');
    // backend.verify() in afterEach fails on a request the page would send before the next tick.

    ticks.next();
    read().flush(overview('attention'));
    await fixture.whenStable();
    expect(text(element)).not.toContain(THROTTLED);
    expect(text(element)).toContain('Needs attention');
  });

  it('says that the service limits the key when its first read is refused, and recovers', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    read().flush(QUOTA, { status: 429, statusText: 'Too Many Requests' });
    await fixture.whenStable();
    expect(text(element)).toContain(THROTTLED);
    expect(text(element)).not.toContain('Loading');
    expect(text(element)).not.toContain('quota');

    ticks.next();
    read().flush(overview('clean'));
    await fixture.whenStable();
    expect(text(element)).not.toContain(THROTTLED);
    expect(text(element)).toContain('Clean');
  });

  it('states each tile its own version and time, and never checked for a report without a capture alone', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    read().flush({
      result: {
        reports: [
          {
            name: 'layout',
            kind: 'records',
            snapshotId: '20261105T120000Z',
            collectedAt: new Date(Date.now() - 5 * 60_000).toISOString(),
            atrVersion: 'ai-tools-admin 1.42.0',
            verdict: 'clean',
            stale: false,
          },
          {
            name: 'post-upgrade',
            kind: 'records',
            snapshotId: '20261105T103010Z',
            collectedAt: new Date(Date.now() - 120 * 60_000).toISOString(),
            atrVersion: 'ai-tools-admin 1.41.0',
            verdict: 'clean',
            stale: true,
          },
          {
            name: 'assets',
            kind: 'records',
            snapshotId: '20261105T120011Z',
            verdict: 'malformed',
            errorCode: 'meta-missing',
            stale: false,
          },
          { name: 'status', kind: 'text', verdict: 'notCollected', stale: false },
        ],
      },
    });
    await fixture.whenStable();
    const tiles = Array.from(element.querySelectorAll('li')).map(text);
    expect(tiles[0]).toContain('last checked 5 min ago');
    expect(tiles[0]).toContain('ai-tools-admin 1.42.0');
    expect(tiles[1]).toContain('last checked 2 h ago');
    expect(tiles[1]).toContain('(stale)');
    expect(tiles[1]).toContain('ai-tools-admin 1.41.0');
    expect(tiles[2]).toContain('checked, time unknown');
    expect(tiles[2]).not.toContain('never checked');
    expect(tiles[3]).toContain('never checked');
    expect(text(element)).not.toContain('ATR version unknown');
  });

  it("shows another refusal's message, not the notice", async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    read().flush(
      { responseStatus: { errorCode: 'Forbidden', message: 'refused' } },
      { status: 403, statusText: 'Forbidden' },
    );
    await fixture.whenStable();
    expect(text(element)).toContain('refused');
    expect(text(element)).not.toContain(THROTTLED);
  });
});
