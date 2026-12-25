import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ErrorList } from './error-list';
import { errorInterceptor } from './error.interceptor';
import { SessionState } from './session-api';

describe('errorInterceptor', () => {
  let http: HttpClient;
  let backend: HttpTestingController;
  let navigate: ReturnType<typeof vi.spyOn>;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([errorInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpClient);
    backend = TestBed.inject(HttpTestingController);
    navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  });

  afterEach(() => backend.verify());

  async function fail(status: number): Promise<unknown> {
    const pending = firstValueFrom(http.get('/api/overview')).catch((thrown: unknown) => thrown);
    const request = backend.expectOne('/api/overview');
    if (status === 0) {
      request.error(new ProgressEvent('error'), { status: 0, statusText: '' });
    } else {
      request.flush({ responseStatus: { errorCode: 'X' } }, { status, statusText: 'X' });
    }
    return pending;
  }

  it.each([0, 500, 503])('opens /error/%i and rethrows', async (status) => {
    const error = await fail(status);
    expect(navigate).toHaveBeenCalledWith(['/error', status], { skipLocationChange: true });
    expect((error as { status: number }).status).toBe(status);
  });

  it('leaves the 503 of a busy service to the page, which waits it out', async () => {
    const pending = firstValueFrom(http.get('/api/overview')).catch((thrown: unknown) => thrown);
    backend
      .expectOne('/api/overview')
      .flush(
        { responseStatus: { errorCode: 'ServiceBusy', message: 'busy' } },
        { status: 503, statusText: 'Service Unavailable', headers: { 'Retry-After': '5' } },
      );
    const error = await pending;
    expect(navigate).not.toHaveBeenCalled();
    expect(TestBed.inject(ErrorList).errors()).toEqual([]);
    expect((error as { status: number }).status).toBe(503);
  });

  it.each([
    ['of a snapshot that cannot be read', { responseStatus: { errorCode: 'SnapshotUnavailable' } }],
    ['without an envelope', 'Service Unavailable'],
    ['without a body', null],
  ])('opens /error/503 for a 503 %s', async (_, body) => {
    const pending = firstValueFrom(http.get('/api/overview')).catch((thrown: unknown) => thrown);
    backend
      .expectOne('/api/overview')
      .flush(body, { status: 503, statusText: 'Service Unavailable' });
    await pending;
    expect(navigate).toHaveBeenCalledWith(['/error', 503], { skipLocationChange: true });
  });

  it.each([0, 400, 403, 500, 502, 503])('lists a %i with its request', async (status) => {
    await fail(status);
    const [error, ...others] = TestBed.inject(ErrorList).errors();
    expect(others).toEqual([]);
    expect(error.source).toBe('server');
    expect(error.title).toBe(status === 0 ? 'no response' : `${status} X`);
    expect(error.request).toBe('GET /api/overview');
  });

  it.each([401, 404, 410, 429])('does not list a %i, which the client answers', async (status) => {
    await fail(status);
    expect(TestBed.inject(ErrorList).errors()).toEqual([]);
  });

  it.each([
    [400, 0],
    [403, 0],
    [500, 1],
    [0, 1],
  ])('of a sign-in that ends with a %i, lists %i errors', async (status, listed) => {
    const pending = firstValueFrom(http.post('/api/session', { apiKey: 'secret' })).catch(
      (thrown: unknown) => thrown,
    );
    const request = backend.expectOne('/api/session');
    if (status === 0) {
      request.error(new ProgressEvent('error'), { status: 0, statusText: '' });
    } else {
      request.flush({ responseStatus: { errorCode: 'X' } }, { status, statusText: 'X' });
    }
    await pending;
    const errors = TestBed.inject(ErrorList).errors();
    expect(errors).toHaveLength(listed);
    expect(JSON.stringify(errors)).not.toContain('secret');
  });

  it.each([400, 403, 404, 410, 429])('leaves a %i to the page', async (status) => {
    const error = await fail(status);
    expect(navigate).not.toHaveBeenCalled();
    expect((error as { status: number }).status).toBe(status);
  });

  it('opens the key page on a 401, with the address to come back to', async () => {
    vi.spyOn(TestBed.inject(Router), 'url', 'get').mockReturnValue('/report/layout');
    const error = await fail(401);
    expect(navigate).toHaveBeenCalledWith(['/sign-in'], {
      queryParams: { returnUrl: '/report/layout' },
    });
    expect((error as { status: number }).status).toBe(401);
  });

  it('opens the key page without a return address from the overview', async () => {
    await fail(401);
    expect(navigate).toHaveBeenCalledWith(['/sign-in'], { queryParams: {} });
  });

  it('stays on the key page when a 401 arrives there', async () => {
    vi.spyOn(TestBed.inject(Router), 'url', 'get').mockReturnValue(
      '/sign-in?returnUrl=%2Freport%2Flayout',
    );
    await fail(401);
    expect(navigate).not.toHaveBeenCalled();
  });

  it('leaves the 401 of a refused key to the key page', async () => {
    const pending = firstValueFrom(http.post('/api/session', { apiKey: 'x' })).catch(
      (thrown: unknown) => thrown,
    );
    backend
      .expectOne('/api/session')
      .flush({ responseStatus: { errorCode: 'Unauthorized' } }, { status: 401, statusText: 'X' });
    expect(((await pending) as { status: number }).status).toBe(401);
    expect(navigate).not.toHaveBeenCalled();
  });

  it('tells the key page when the request after an accepted sign-in is a 401', async () => {
    const state = TestBed.inject(SessionState);
    state.awaitingFirstAnswer = true;
    await fail(401);
    expect(state.cookieNotKept()).toBe(true);
    expect(state.awaitingFirstAnswer).toBe(false);
  });

  it('takes a 401 long after the sign-in as an ended session', async () => {
    const state = TestBed.inject(SessionState);
    state.awaitingFirstAnswer = true;
    const pending = firstValueFrom(http.get('/api/overview'));
    backend.expectOne('/api/overview').flush({ result: { reports: [] } });
    await pending;
    await fail(401);
    expect(state.cookieNotKept()).toBe(false);
  });

  it('ends a request in flight when a sign-out starts, and not the sign-out itself', async () => {
    const state = TestBed.inject(SessionState);
    let answered = false;
    let ended = false;
    http
      .get('/api/overview')
      .subscribe({ next: () => (answered = true), complete: () => (ended = true) });
    const signOut = firstValueFrom(http.delete('/api/session'));
    const read = backend.expectOne('/api/overview');

    state.leaving.next(true);
    expect(read.cancelled).toBe(true);
    expect(ended).toBe(true);
    expect(answered).toBe(false);

    backend.expectOne('/api/session').flush({ result: {} });
    await expect(signOut).resolves.toEqual({ result: {} });
  });

  it('sends no request while a sign-out waits for its answer, and sends them again after it', async () => {
    const state = TestBed.inject(SessionState);
    let ended = false;
    state.leaving.next(true);
    http.get('/api/overview').subscribe({ complete: () => (ended = true) });
    backend.expectNone('/api/overview');
    expect(ended).toBe(true);

    state.leaving.next(false);
    const pending = firstValueFrom(http.get('/api/overview'));
    backend.expectOne('/api/overview').flush({ result: { reports: [] } });
    await expect(pending).resolves.toEqual({ result: { reports: [] } });
  });

  it('passes a success through', async () => {
    const pending = firstValueFrom(http.get('/api/overview'));
    backend.expectOne('/api/overview').flush({ result: { reports: [] } });
    await expect(pending).resolves.toEqual({ result: { reports: [] } });
    expect(navigate).not.toHaveBeenCalled();
  });
});
