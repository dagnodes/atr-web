import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import {
  ELAPSED,
  INVALID_ANSWER,
  REFRESH,
  REFRESH_FAILED,
  SERVICE_BUSY,
  THROTTLED,
} from '@dagnodes/atr-web-platform';
import { Subject } from 'rxjs';
import { OverviewPage } from './overview';

const QUOTA = { responseStatus: { errorCode: 'QuotaExceeded', message: 'quota' } };
const TOO_MANY = { status: 429, statusText: 'Too Many Requests' };
const BUSY = { responseStatus: { errorCode: 'ServiceBusy', message: 'no place' } };
const UNAVAILABLE = {
  status: 503,
  statusText: 'Service Unavailable',
  headers: { 'Retry-After': '5' },
};
const FORBIDDEN = { responseStatus: { errorCode: 'Forbidden', message: 'refused' } };
const CLEAN_STYLE = 'bg-emerald-100';
const UNKNOWN_STYLE = 'border-slate-400';

function overview(verdict: string, kind = 'records') {
  return {
    result: {
      reports: [
        {
          name: 'layout',
          kind,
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
  /** The page's elapsed clock, in milliseconds, which `later` moves; the wall clock is the test bed's. */
  let elapsed: number;
  const later = (seconds: number) => (elapsed += seconds * 1000);

  async function open() {
    ticks = new Subject<void>();
    elapsed = 0;
    TestBed.configureTestingModule({
      imports: [OverviewPage],
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: REFRESH, useValue: ticks },
        { provide: ELAPSED, useValue: () => elapsed },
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

  describe('under a busy service', () => {
    afterEach(() => vi.useRealTimers());
    /** Sets the wall clock, which the page shows times by and does not measure a wait by. */
    const setWallClock = (iso: string) =>
      vi.useFakeTimers({ toFake: ['Date'], now: new Date(iso) });

    it('keeps its tiles under a notice of its own, and reads again on a refresh after the Retry-After', async () => {
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      read().flush(overview('clean'));
      await fixture.whenStable();

      ticks.next();
      read().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();
      expect(text(element)).toContain(SERVICE_BUSY);
      expect(text(element)).not.toContain(THROTTLED);
      expect(text(element)).not.toContain(REFRESH_FAILED);
      expect(text(element)).not.toContain('no place');
      expect(text(element)).toContain('Clean');

      later(5);
      ticks.next();
      read().flush(overview('attention'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(SERVICE_BUSY);
      expect(text(element)).toContain('Needs attention');
    });

    it('sends nothing on a refresh that comes before the Retry-After has passed', async () => {
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      read().flush(overview('clean'));
      await fixture.whenStable();
      ticks.next();
      read().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();

      later(4.999);
      ticks.next();
      backend.expectNone('/api/overview');
      await fixture.whenStable();
      expect(text(element)).toContain(SERVICE_BUSY);

      later(0.001);
      ticks.next();
      read().flush(overview('clean'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(SERVICE_BUSY);
    });

    it('says that the service is busy when its first read is refused, and recovers', async () => {
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      read().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();
      expect(text(element)).toContain(SERVICE_BUSY);
      expect(text(element)).not.toContain('Loading');

      later(5);
      ticks.next();
      read().flush(overview('clean'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(SERVICE_BUSY);
      expect(text(element)).toContain('Clean');
    });

    it('shows the line of the last refusal when a busy service is followed by the quota, and the other way', async () => {
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      read().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();

      later(5);
      ticks.next();
      read().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      expect(text(element)).toContain(THROTTLED);
      expect(text(element)).not.toContain(SERVICE_BUSY);

      ticks.next();
      read().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();
      expect(text(element)).toContain(SERVICE_BUSY);
      expect(text(element)).not.toContain(THROTTLED);
      later(5);
      ticks.next();
      read().flush(overview('clean'));
    });

    it('shows a 503 with another code as the failure it is', async () => {
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      read().flush(
        { responseStatus: { errorCode: 'SnapshotUnavailable', message: 'no snapshot' } },
        UNAVAILABLE,
      );
      await fixture.whenStable();
      expect(text(element)).toContain('no snapshot');
      expect(text(element)).not.toContain(SERVICE_BUSY);
      // No Retry-After is waited for: the next refresh reads again.
      ticks.next();
      read().flush(overview('clean'));
    });

    it('reads on the next refresh after it recovered, whatever the wall clock was set to meanwhile', async () => {
      setWallClock('2026-11-05T12:00:00Z');
      const fixture = await open();
      read().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();
      later(5);
      ticks.next();
      read().flush(overview('clean'));
      await fixture.whenStable();

      // An hour back: a wait kept as a time of the wall clock would last until that clock caught up.
      setWallClock('2026-11-05T11:00:05Z');
      ticks.next();
      read().flush(overview('attention'));
      await fixture.whenStable();
      expect(text(fixture.nativeElement as HTMLElement)).toContain('Needs attention');
    });

    it('waits out the Retry-After by the elapsed clock when the wall clock is set ahead', async () => {
      setWallClock('2026-11-05T12:00:00Z');
      const fixture = await open();
      read().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();

      setWallClock('2026-11-05T13:00:00Z');
      later(0.001);
      ticks.next();
      backend.expectNone('/api/overview');
      later(4.999);
      ticks.next();
      read().flush(overview('clean'));
    });

    it('reads on the next refresh after a failure or a 429, with the wall clock set back', async () => {
      setWallClock('2026-11-05T12:00:00Z');
      const fixture = await open();
      read().flush(FORBIDDEN, { status: 403, statusText: 'Forbidden' });
      await fixture.whenStable();
      setWallClock('2026-11-05T11:00:00Z');
      ticks.next();
      read().flush(QUOTA, TOO_MANY);
      await fixture.whenStable();
      setWallClock('2026-11-05T10:00:00Z');
      ticks.next();
      read().flush(overview('clean'));
    });

    it('sends nothing after the page is left while it waits', async () => {
      const fixture = await open();
      read().flush(BUSY, UNAVAILABLE);
      await fixture.whenStable();
      fixture.destroy();
      later(5);
      ticks.next();
      backend.expectNone('/api/overview');
    });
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
            snapshotErrorCode: 'meta-missing',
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
    read().flush(FORBIDDEN, { status: 403, statusText: 'Forbidden' });
    await fixture.whenStable();
    expect(text(element)).toContain('refused');
    expect(text(element)).not.toContain(THROTTLED);
    expect(text(element)).not.toContain(REFRESH_FAILED);
  });

  // The line is the service's message, and the page shows a line by its text: an empty one showed "Loading…" on the
  // first read and no line over the tiles.
  it.each([[''], [' \n'], [undefined]])(
    'says the status of a refusal whose message is %j, on the first read and over its tiles',
    async (message) => {
      const refusal = { responseStatus: { errorCode: 'Forbidden', message } };
      const line = 'The request failed with status 403.';
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      read().flush(refusal, { status: 403, statusText: 'Forbidden' });
      await fixture.whenStable();
      expect(text(element)).toContain(line);
      expect(text(element)).not.toContain('Loading');

      ticks.next();
      read().flush(overview('clean'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(line);

      ticks.next();
      read().flush(refusal, { status: 403, statusText: 'Forbidden' });
      await fixture.whenStable();
      expect(element.querySelector('[role=alert]')?.textContent).toBe(`${REFRESH_FAILED} ${line}`);
      expect(text(element)).toContain('Clean');
    },
  );

  // A message that is no string does not cost the failure its status: the quota's line and the invalid answer's
  // are chosen by it.
  it.each([[5], [['quota']], [{ text: 'quota' }]])(
    'tells a 429 and a failed 200 by their status when the message is %j',
    async (message) => {
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      read().flush({ responseStatus: { errorCode: 'QuotaExceeded', message } }, TOO_MANY);
      await fixture.whenStable();
      expect(element.querySelector('[role=status]')?.textContent).toBe(THROTTLED);
      expect(text(element)).not.toContain('TypeError');

      ticks.next();
      read().flush({ ...overview('clean'), responseStatus: { errorCode: 'Conflict', message } });
      await fixture.whenStable();
      expect(text(element)).toContain(INVALID_ANSWER);
      expect(text(element)).not.toContain(THROTTLED);
      expect(text(element)).not.toContain('TypeError');
    },
  );

  // A 2xx the client cannot take as an answer: an envelope without a result, and one with an error beside it.
  const INVALID: [string, object][] = [
    ['holds no result', {}],
    [
      'carries an error beside its result',
      { ...overview('clean'), responseStatus: { errorCode: 'Conflict', message: 'server text' } },
    ],
  ];

  it.each(INVALID)(
    'says that the answer was invalid when the first 200 %s, and recovers',
    async (_, body) => {
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      read().flush(body);
      await fixture.whenStable();
      expect(text(element)).toContain(INVALID_ANSWER);
      expect(text(element)).not.toContain('status 200');
      expect(text(element)).not.toContain('server text');
      expect(text(element)).not.toContain('Loading');
      expect(text(element)).not.toContain(REFRESH_FAILED);
      expect(text(element)).not.toContain('Clean');

      ticks.next();
      read().flush(overview('clean'));
      await fixture.whenStable();
      expect(text(element)).not.toContain(INVALID_ANSWER);
      expect(text(element)).toContain('Clean');
    },
  );

  it.each(INVALID)(
    'keeps its tiles under a line that the refresh failed when a 200 %s, and recovers',
    async (_, body) => {
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      read().flush(overview('attention'));
      await fixture.whenStable();

      ticks.next();
      read().flush(body);
      await fixture.whenStable();
      expect(element.querySelector('[role=alert]')?.textContent).toBe(
        `${REFRESH_FAILED} ${INVALID_ANSWER}`,
      );
      expect(text(element)).toContain('Needs attention');
      expect(text(element)).not.toContain('Clean');

      ticks.next();
      read().flush(overview('clean'));
      await fixture.whenStable();
      expect(element.querySelector('[role=alert]')).toBeNull();
      expect(text(element)).toContain('Clean');
    },
  );

  it("keeps its tiles under a refusal's message when a refresh is refused", async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    read().flush(overview('clean'));
    await fixture.whenStable();

    ticks.next();
    read().flush(FORBIDDEN, { status: 403, statusText: 'Forbidden' });
    await fixture.whenStable();
    expect(element.querySelector('[role=alert]')?.textContent).toBe(`${REFRESH_FAILED} refused`);
    expect(text(element)).toContain('Clean');
  });

  it('shows the quota line in place of a failure, and a failure in place of the quota line', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    read().flush({});
    await fixture.whenStable();
    expect(text(element)).toContain(INVALID_ANSWER);

    ticks.next();
    read().flush(QUOTA, TOO_MANY);
    await fixture.whenStable();
    expect(text(element)).toContain(THROTTLED);
    expect(text(element)).not.toContain(INVALID_ANSWER);

    ticks.next();
    read().flush({});
    await fixture.whenStable();
    expect(text(element)).toContain(INVALID_ANSWER);
    expect(text(element)).not.toContain(THROTTLED);

    ticks.next();
    read().flush(overview('clean'));
    await fixture.whenStable();
    expect(text(element)).not.toContain(INVALID_ANSWER);
    expect(text(element)).not.toContain(THROTTLED);
    expect(text(element)).toContain('Clean');
  });

  it("shows one line over its tiles, the last read's: the quota, then a failure, then the quota", async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    read().flush(overview('clean'));
    await fixture.whenStable();

    ticks.next();
    read().flush(QUOTA, TOO_MANY);
    await fixture.whenStable();
    expect(element.querySelector('[role=status]')?.textContent).toBe(THROTTLED);
    expect(element.querySelector('[role=alert]')).toBeNull();

    ticks.next();
    read().flush({});
    await fixture.whenStable();
    expect(element.querySelector('[role=status]')).toBeNull();
    expect(element.querySelector('[role=alert]')?.textContent).toContain(INVALID_ANSWER);

    ticks.next();
    read().flush(QUOTA, TOO_MANY);
    await fixture.whenStable();
    expect(element.querySelector('[role=status]')?.textContent).toBe(THROTTLED);
    expect(element.querySelector('[role=alert]')).toBeNull();
    expect(text(element)).toContain('Clean');
  });

  // A tab opened before an upgrade runs the earlier client, which the newer service answers with tokens it lacks;
  // the other three name what every object inherits.
  it.each(['degraded', 'constructor', '__proto__', 'toString'])(
    'shows the verdict %s as an unknown verdict with the token, not as Clean and not empty',
    async (verdict) => {
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      read().flush(overview(verdict));
      await fixture.whenStable();
      const badge = element.querySelector('app-verdict-badge span');
      expect(badge?.textContent).toBe(`Unknown verdict: ${verdict}`);
      expect(badge?.className).toContain(UNKNOWN_STYLE);
      expect(badge?.className).not.toContain(CLEAN_STYLE);
    },
  );

  it.each(['archive', 'constructor', '__proto__'])(
    'says of a tile of the kind %s that this client does not know it, counts or none',
    async (kind) => {
      const fixture = await open();
      const element = fixture.nativeElement as HTMLElement;
      const counted = overview('clean', kind);
      Object.assign(counted.result.reports[0], {
        counts: { attention: 0, unreadable: 0, info: 0, ok: 7 },
      });
      read().flush(counted);
      await fixture.whenStable();
      const line = `kind ${kind}, which this client does not know`;
      expect(text(element)).toContain(line);
      expect(text(element)).not.toContain('7 ok');

      ticks.next();
      read().flush(overview('clean', kind));
      await fixture.whenStable();
      expect(text(element)).toContain(line);
      expect(text(element)).not.toContain('no counts');
      expect(text(element)).not.toContain('text report');
    },
  );

  it('says of a known kind what it said before: counts, a text report, not collected, no counts', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    const report = { snapshotId: '20261105T120000Z', stale: false };
    read().flush({
      result: {
        reports: [
          {
            ...report,
            name: 'layout',
            kind: 'records',
            verdict: 'attention',
            counts: { attention: 2, unreadable: 0, info: 1, ok: 7 },
          },
          { ...report, name: 'status', kind: 'text', verdict: 'clean' },
          { name: 'assets', kind: 'records', verdict: 'notCollected', stale: false },
          { ...report, name: 'post-upgrade', kind: 'records', verdict: 'failed' },
        ],
      },
    });
    await fixture.whenStable();
    const tiles = Array.from(element.querySelectorAll('li')).map(text);
    expect(tiles[0]).toContain('2 attention · 0 unreadable · 1 info · 7 ok');
    expect(tiles[1]).toContain('text report');
    expect(tiles[2]).toContain('not collected');
    expect(tiles[3]).toContain('no counts');
    expect(text(element)).not.toContain('does not know');
  });
});
