import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import {
  API_ROOT_URL,
  ErrorPage,
  PLATFORM_ROUTES,
  PLATFORM_TEXTS,
  PlatformRoutes,
  PlatformTexts,
  SessionApi,
  SignInPage,
  errorInterceptor,
} from '@dagnodes/atr-web-platform';
import { firstValueFrom } from 'rxjs';
import { ReportsApi } from './core/reports-api';

const ROOT = 'https://admin.example:8443';
const ROUTES: PlatformRoutes = { home: '/start', signIn: '/key', error: '/failed' };
const TEXTS: PlatformTexts = {
  application: 'ATR Admin',
  keyPurpose: 'Administering this host needs an API key.',
  keyFile: { writtenBy: 'setup.sh', path: '/etc/example/admin-key' },
  errors: { '503': 'The admin service is starting.' },
  homeLink: 'Back to the hosts',
};

/**
 * The platform as an application other than ATR Web Eye configures it: one base address for the session client and the
 * reports client, routes and texts of its own, each other than the default.
 */
describe('the platform configured by an application', () => {
  let backend: HttpTestingController;
  let router: Router;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([errorInterceptor])),
        provideHttpClientTesting(),
        { provide: API_ROOT_URL, useValue: ROOT },
        { provide: PLATFORM_ROUTES, useValue: ROUTES },
        { provide: PLATFORM_TEXTS, useValue: TEXTS },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
  });

  afterEach(() => backend.verify());

  const failed = (status: number) => ({
    body: { responseStatus: { errorCode: 'X' } },
    init: { status, statusText: 'X' },
  });

  it('sends a session request to the base address', async () => {
    const pending = firstValueFrom(TestBed.inject(SessionApi).signIn('atr.0a1b2c3d.k'));
    backend
      .expectOne(`${ROOT}/api/session`)
      .flush({ result: { expiresAt: '2027-03-12T10:00:00Z' } });
    await expect(pending).resolves.toEqual({ expiresAt: '2027-03-12T10:00:00Z' });
  });

  it('sends a report request to the base address', async () => {
    const pending = firstValueFrom(TestBed.inject(ReportsApi).report('layout'));
    const report = { name: 'layout', kind: 'Records', verdict: 'Clean', stale: false };
    backend.expectOne(`${ROOT}/api/reports/layout`).flush({ result: { report } });
    await expect(pending).resolves.toEqual({ report });
  });

  it('opens its key page on a 401 with the address to return to, and its error page on a 503', async () => {
    const navigate = vi.spyOn(router, 'navigate').mockResolvedValue(true);
    vi.spyOn(router, 'url', 'get').mockReturnValue('/report/layout');
    const api = TestBed.inject(ReportsApi);

    const signIn = firstValueFrom(api.overview()).catch((thrown: unknown) => thrown);
    const unauthorized = failed(401);
    backend.expectOne(`${ROOT}/api/overview`).flush(unauthorized.body, unauthorized.init);
    await signIn;
    expect(navigate).toHaveBeenCalledWith(['/key'], {
      queryParams: { returnUrl: '/report/layout' },
    });

    const error = firstValueFrom(api.overview()).catch((thrown: unknown) => thrown);
    const unavailable = failed(503);
    backend.expectOne(`${ROOT}/api/overview`).flush(unavailable.body, unavailable.init);
    await error;
    expect(navigate).toHaveBeenCalledWith(['/failed', 503], { skipLocationChange: true });
  });

  it('returns from its key page to its home page, not to the key page', async () => {
    const navigateByUrl = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
    const fixture = TestBed.createComponent(SignInPage);
    fixture.componentRef.setInput('returnUrl', '/key');
    await fixture.whenStable();
    const page = fixture.nativeElement as HTMLElement;
    (page.querySelector('input') as HTMLInputElement).value = 'atr.0a1b2c3d.k';
    page.querySelector('form')?.dispatchEvent(new Event('submit', { cancelable: true }));
    backend
      .expectOne(`${ROOT}/api/session`)
      .flush({ result: { expiresAt: '2027-03-12T10:00:00Z' } });
    await fixture.whenStable();
    expect(navigateByUrl).toHaveBeenCalledWith('/start');
  });

  it('says its own texts on the key page and the error page', async () => {
    const signIn = TestBed.createComponent(SignInPage);
    await signIn.whenStable();
    const keyPage = signIn.nativeElement as HTMLElement;
    expect(keyPage.textContent).toContain(TEXTS.keyPurpose);
    expect(keyPage.textContent).toContain('setup.sh wrote yours to /etc/example/admin-key.');

    (keyPage.querySelector('input') as HTMLInputElement).value = 'atr.0a1b2c3d.k';
    keyPage.querySelector('form')?.dispatchEvent(new Event('submit', { cancelable: true }));
    const forbidden = failed(403);
    backend.expectOne(`${ROOT}/api/session`).flush(forbidden.body, forbidden.init);
    await signIn.whenStable();
    expect(keyPage.querySelector('[role=alert]')?.textContent).toContain(
      'Open ATR Admin at the address the service is configured for.',
    );

    const error = TestBed.createComponent(ErrorPage);
    error.componentRef.setInput('code', '503');
    await error.whenStable();
    const errorPage = error.nativeElement as HTMLElement;
    expect(errorPage.textContent).toContain('The admin service is starting.');
    expect(errorPage.querySelector('a')?.getAttribute('href')).toBe('/start');
    expect(errorPage.querySelector('a')?.textContent).toBe('Back to the hosts');

    error.componentRef.setInput('code', '0');
    await error.whenStable();
    expect(errorPage.textContent).toContain('No complete answer arrived from the service.');
  });
});
