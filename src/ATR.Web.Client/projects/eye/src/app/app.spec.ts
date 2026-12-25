import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { ErrorList, SessionApi, SessionState } from '@dagnodes/atr-web-platform';
import { App } from './app';
import { routes } from './app.routes';

@Component({ template: '' })
class Blank {}

describe('App', () => {
  let fixture: ComponentFixture<App>;
  let backend: HttpTestingController;
  let router: Router;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [App],
      providers: [
        provideRouter([
          { path: '', component: Blank },
          { path: 'sign-in', component: Blank },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    }).compileComponents();
    backend = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
    fixture = TestBed.createComponent(App);
    await router.navigateByUrl('/');
    await fixture.whenStable();
  });

  afterEach(() => backend.verify());

  const signOut = () =>
    (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>('header button');

  // The line is about the session the sign-out was meant to end. A reader who then signs in, as after the 401 that
  // follows an ended session, has another session, which no sign-out has failed to end.
  it('drops the line of an unconfirmed sign-out once a sign-in starts another session', async () => {
    const alert = () => (fixture.nativeElement as HTMLElement).querySelector('header [role=alert]');
    signOut()?.click();
    backend
      .expectOne('/api/session')
      .error(new ProgressEvent('error'), { status: 0, statusText: '' });
    await fixture.whenStable();
    expect(alert()).not.toBeNull();

    // The key page and back without a sign-in: the session is the same, and so is what is known of it.
    await router.navigateByUrl('/sign-in');
    await router.navigateByUrl('/');
    await fixture.whenStable();
    expect(alert()).not.toBeNull();

    TestBed.inject(SessionApi).signIn('atr.0a1b2c3d.k').subscribe();
    backend.expectOne('/api/session').flush({ result: { expiresAt: '2027-03-12T10:00:00Z' } });
    await fixture.whenStable();
    expect(alert()).toBeNull();
  });

  it('keeps the line of an unconfirmed sign-out when a sign-in is refused', async () => {
    signOut()?.click();
    backend
      .expectOne('/api/session')
      .error(new ProgressEvent('error'), { status: 0, statusText: '' });
    await fixture.whenStable();

    TestBed.inject(SessionApi)
      .signIn('atr.0a1b2c3d.k')
      .subscribe({ error: () => undefined });
    backend
      .expectOne('/api/session')
      .flush({ responseStatus: { errorCode: 'Unauthorized' } }, { status: 401, statusText: 'X' });
    await fixture.whenStable();
    expect(
      (fixture.nativeElement as HTMLElement).querySelector('header [role=alert]'),
    ).not.toBeNull();
  });

  it('shows the errors ahead of the header, on every page, and drops them with the session', async () => {
    const element = fixture.nativeElement as HTMLElement;
    const boxes = () => element.querySelectorAll('app-error-boxes [role=alert]');
    TestBed.inject(ErrorList).addClientError(new TypeError('x is undefined'));
    await fixture.whenStable();
    expect(element.firstElementChild?.tagName).toBe('APP-ERROR-BOXES');
    expect(boxes()).toHaveLength(1);

    await router.navigateByUrl('/sign-in');
    await router.navigateByUrl('/');
    await fixture.whenStable();
    expect(boxes()).toHaveLength(1);

    signOut()?.click();
    backend.expectOne('/api/session').flush({ result: {} });
    await fixture.whenStable();
    expect(boxes()).toHaveLength(0);
  });

  it('names the application in the shell heading', () => {
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.querySelector('h1')?.textContent).toBe('ATR Web Eye');
  });

  it("names the application in every page's title", () => {
    expect(routes.map((route) => route.title)).toEqual([
      'ATR Web Eye',
      'ATR Web Eye — report',
      'ATR Web Eye — sign in',
      'ATR Web Eye — error',
      'ATR Web Eye — not found',
    ]);
  });

  it('signs out and opens the key page once the service expired the cookie', async () => {
    signOut()?.click();
    const request = backend.expectOne('/api/session');
    expect(request.request.method).toBe('DELETE');
    request.flush({ result: {} });
    await fixture.whenStable();
    expect(router.url).toBe('/sign-in');
    expect(signOut()).toBeNull();
  });

  it("ends the page's requests before it asks the service to sign out", async () => {
    let left = false;
    const leaving = TestBed.inject(SessionState).leaving;
    leaving.subscribe((value) => {
      if (value) {
        left = true;
        backend.expectNone('/api/session');
      }
    });
    signOut()?.click();
    expect(left).toBe(true);
    backend.expectOne('/api/session').flush({ result: {} });
    await fixture.whenStable();
    expect(leaving.value).toBe(false);
  });

  it('sends one sign-out while its answer is pending, and disables the button', async () => {
    signOut()?.click();
    signOut()?.click();
    await fixture.whenStable();
    expect(signOut()?.disabled).toBe(true);
    backend.expectOne('/api/session').flush({ result: {} });
    await fixture.whenStable();
  });

  const NOT_CONFIRMED = 'Sign-out could not be confirmed; the session may still be open.';
  const alert = () =>
    (fixture.nativeElement as HTMLElement).querySelector('header [role=alert]')?.textContent;

  // The service expires the cookie before it writes its answer, so no failure tells whether the session ended: a
  // refusal, an answer that cannot be read and no answer have the one line.
  it.each([
    [
      'is refused',
      (request: TestRequest) =>
        request.flush(
          { responseStatus: { errorCode: 'Forbidden' } },
          { status: 403, statusText: 'X' },
        ),
    ],
    ['is answered with a 200 that holds no result', (request: TestRequest) => request.flush({})],
    [
      'is not answered',
      (request: TestRequest) =>
        request.error(new ProgressEvent('error'), { status: 0, statusText: '' }),
    ],
  ])('stays and says that it could not be confirmed when the sign-out %s', async (_, answer) => {
    signOut()?.click();
    answer(backend.expectOne('/api/session'));
    await fixture.whenStable();
    expect(router.url).toBe('/');
    expect(alert()).toBe(NOT_CONFIRMED);
    expect(signOut()?.disabled).toBe(false);

    signOut()?.click();
    backend.expectOne('/api/session').flush({ result: {} });
    await fixture.whenStable();
    expect(router.url).toBe('/sign-in');

    // The sign-out that was answered is the last one: back on a page with the header, its line is gone.
    await router.navigateByUrl('/');
    await fixture.whenStable();
    expect(alert()).toBeUndefined();
  });
});
