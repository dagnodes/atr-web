import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { INVALID_ANSWER } from '../core/api-error';
import { SessionState } from '../core/session-api';
import { SignInPage } from './sign-in';

const KEY = 'atr.0a1b2c3d.' + 'k'.repeat(64);

describe('SignInPage', () => {
  let backend: HttpTestingController;
  let fixture: ComponentFixture<SignInPage>;
  let navigateByUrl: ReturnType<typeof vi.spyOn>;

  async function open(returnUrl?: string) {
    TestBed.configureTestingModule({
      imports: [SignInPage],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    backend = TestBed.inject(HttpTestingController);
    navigateByUrl = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    fixture = TestBed.createComponent(SignInPage);
    fixture.componentRef.setInput('returnUrl', returnUrl);
    await fixture.whenStable();
  }

  afterEach(() => backend.verify());

  const page = () => fixture.nativeElement as HTMLElement;
  const field = () => page().querySelector('input') as HTMLInputElement;
  const button = () => page().querySelector('button') as HTMLButtonElement;

  async function submit(value: string) {
    field().value = value;
    page()
      .querySelector('form')
      ?.dispatchEvent(new Event('submit', { cancelable: true }));
    await fixture.whenStable();
  }

  it('posts the key once, clears the field and opens the address the reader came from', async () => {
    await open('/report/layout');
    await submit(`  ${KEY}\n`);
    const request = backend.expectOne('/api/session');
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ apiKey: KEY });
    expect(field().value).toBe('');
    expect(button().disabled).toBe(true);

    request.flush({ result: { expiresAt: '2027-03-12T10:00:00Z' } });
    await fixture.whenStable();
    expect(navigateByUrl).toHaveBeenCalledWith('/report/layout');
  });

  it('opens the overview when the return address is not a path of this application', async () => {
    await open('//attacker.example/');
    await submit(KEY);
    backend.expectOne('/api/session').flush({ result: { expiresAt: '2027-03-12T10:00:00Z' } });
    await fixture.whenStable();
    expect(navigateByUrl).toHaveBeenCalledWith('/');
  });

  it.each([
    [401, 'does not accept this key'],
    [429, 'Too many keys were refused'],
    [403, 'refused this page as the origin'],
  ])('says why a %i refused the key and takes another', async (status, message) => {
    await open();
    await submit(KEY);
    backend
      .expectOne('/api/session')
      .flush(
        { responseStatus: { errorCode: 'X', message: 'server text' } },
        { status, statusText: 'X' },
      );
    await fixture.whenStable();
    expect(page().querySelector('[role=alert]')?.textContent).toContain(message);
    expect(field().value).toBe('');
    expect(navigateByUrl).not.toHaveBeenCalled();
    expect(button().disabled).toBe(false);

    await submit(KEY);
    backend.expectOne('/api/session').flush({ result: { expiresAt: '2027-03-12T10:00:00Z' } });
    await fixture.whenStable();
    expect(page().querySelector('[role=alert]')).toBeNull();
    expect(navigateByUrl).toHaveBeenCalledWith('/');
  });

  it("tells the 429 of the key's request quota from the 429 of refused keys", async () => {
    await open();
    await submit(KEY);
    backend
      .expectOne('/api/session')
      .flush(
        { responseStatus: { errorCode: 'QuotaExceeded', message: 'server text' } },
        { status: 429, statusText: 'Too Many Requests' },
      );
    await fixture.whenStable();
    const alert = page().querySelector('[role=alert]')?.textContent;
    expect(alert).toContain('accepts this key and is limiting its requests');
    expect(alert).not.toContain('Too many keys were refused');
    expect(button().disabled).toBe(false);
  });

  // A 2xx that is no answer does not say whether the session was made, and its status is not what failed.
  it.each([
    ['holds no result', {}],
    [
      'carries an error beside its result',
      {
        result: { expiresAt: '2027-03-12T10:00:00Z' },
        responseStatus: { errorCode: 'Conflict', message: 'server text' },
      },
    ],
  ])('says that the answer was invalid when a 200 %s, and takes another', async (_, body) => {
    await open();
    await submit(KEY);
    backend.expectOne('/api/session').flush(body);
    await fixture.whenStable();
    expect(page().querySelector('[role=alert]')?.textContent).toBe(INVALID_ANSWER);
    expect(navigateByUrl).not.toHaveBeenCalled();
    expect(TestBed.inject(SessionState).awaitingFirstAnswer).toBe(false);
    expect(button().disabled).toBe(false);
  });

  it('says so when the browser did not keep the cookie, until the next sign-in', async () => {
    await open();
    const state = TestBed.inject(SessionState);
    state.cookieNotKept.set(true);
    await fixture.whenStable();
    expect(page().querySelector('[role=alert]')?.textContent).toContain(
      'did not send the session cookie',
    );

    await submit(KEY);
    expect(state.cookieNotKept()).toBe(false);
    backend.expectOne('/api/session').flush({ result: { expiresAt: '2027-03-12T10:00:00Z' } });
    await fixture.whenStable();
    expect(state.awaitingFirstAnswer).toBe(true);
  });

  it('says where to sign in when the service refuses this host name', async () => {
    await open();
    await submit(KEY);
    backend.expectOne('/api/session').flush(
      {
        responseStatus: {
          errorCode: 'WrongSessionHost',
          message: 'server text',
          meta: { sessionHost: 'atr.localhost', traceId: 't' },
        },
      },
      { status: 403, statusText: 'X' },
    );
    await fixture.whenStable();
    const alert = page().querySelector('[role=alert]')?.textContent ?? '';
    expect(alert).toContain(
      `${location.protocol}//atr.localhost${location.port ? ':' + location.port : ''},`,
    );
    expect(alert).not.toContain('refused this page as the origin');
  });

  it.each([[''], ['  '], [undefined], [5], [['server text']], [{ text: 'server text' }]])(
    'says the line of a 403 when the refusal of this host name carries the message %j and no host',
    async (message) => {
      await open();
      await submit(KEY);
      backend
        .expectOne('/api/session')
        .flush(
          { responseStatus: { errorCode: 'WrongSessionHost', message } },
          { status: 403, statusText: 'X' },
        );
      await fixture.whenStable();
      expect(page().querySelector('[role=alert]')?.textContent).toContain(
        'refused this page as the origin',
      );
    },
  );

  it("says the service's message when the refusal of this host name carries one and no host", async () => {
    await open();
    await submit(KEY);
    backend
      .expectOne('/api/session')
      .flush(
        { responseStatus: { errorCode: 'WrongSessionHost', message: ' server text ' } },
        { status: 403, statusText: 'X' },
      );
    await fixture.whenStable();
    expect(page().querySelector('[role=alert]')?.textContent).toBe('server text');
  });

  it.each([[5], [['server text']]])(
    'says that the answer was invalid when a 200 carries an error whose message is %j',
    async (message) => {
      await open();
      await submit(KEY);
      backend.expectOne('/api/session').flush({
        result: { expiresAt: '2027-03-12T10:00:00Z' },
        responseStatus: { errorCode: 'Conflict', message },
      });
      await fixture.whenStable();
      expect(page().querySelector('[role=alert]')?.textContent).toBe(INVALID_ANSWER);
      expect(button().disabled).toBe(false);
    },
  );

  it('sends nothing for an empty field', async () => {
    await open();
    await submit('   ');
    backend.expectNone('/api/session');
  });

  it('keeps the key out of the page: a password field the browser does not complete', async () => {
    await open();
    expect(field().type).toBe('password');
    expect(field().autocomplete).toBe('off');
  });
});
