import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { createSession } from '../../api/functions';
import { CreateSessionResponse } from '../../api/models';
import { ApiError, isInvalidAnswer, unwrap } from './api-error';
import { errorInterceptor } from './error.interceptor';

const JSON_TYPE = { 'content-type': 'application/json' };
const CUT = '{"result":{"expiresAt":"2027-03-';

/** A body that gives `prefix` and then fails, as a connection lost while the answer is read does. */
function failingAfter(prefix: string): ReadableStream<Uint8Array> {
  let sent = false;
  return new ReadableStream<Uint8Array>({
    pull(controller) {
      if (sent) {
        controller.error(new TypeError('network error'));
      } else {
        sent = true;
        controller.enqueue(new TextEncoder().encode(prefix));
      }
    },
  });
}

/**
 * Three answers that are no answer, through Angular's Fetch backend, the interceptor and `unwrap`: the HTTP testing
 * backend takes a parsed body, so it cannot give a body that does not parse or a stream that fails. `fetch` is the
 * one thing stubbed.
 */
describe('a failed answer', () => {
  let http: HttpClient;
  let navigate: ReturnType<typeof vi.spyOn>;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(withInterceptors([errorInterceptor]))],
    });
    http = TestBed.inject(HttpClient);
    navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  });

  afterEach(() => vi.unstubAllGlobals());

  async function answeredWith(response: Response): Promise<ApiError> {
    const fetch = vi.fn(() => Promise.resolve(response));
    vi.stubGlobal('fetch', fetch);
    const error = await firstValueFrom(
      createSession(http, '', { body: { apiKey: 'atr.0a1b2c3d.k' } }).pipe(
        unwrap<CreateSessionResponse>(),
      ),
    ).catch((thrown: unknown) => thrown);
    expect(fetch).toHaveBeenCalledOnce();
    expect(error).toBeInstanceOf(ApiError);
    return error as ApiError;
  }

  it('leaves a 200 whose JSON ends early to the page, as status 200', async () => {
    const error = await answeredWith(new Response(CUT, { status: 200, headers: JSON_TYPE }));
    expect(error.status).toBe(200);
    expect(error.responseStatus).toBeUndefined();
    expect(isInvalidAnswer(error)).toBe(true);
    expect(navigate).not.toHaveBeenCalled();
  });

  it('leaves a 200 whose envelope holds no result to the page, as status 200', async () => {
    const error = await answeredWith(new Response('{}', { status: 200, headers: JSON_TYPE }));
    expect(error.status).toBe(200);
    expect(isInvalidAnswer(error)).toBe(true);
    expect(navigate).not.toHaveBeenCalled();
  });

  it('opens the error page for a 200 whose stream fails after a part of it, as status 0', async () => {
    const error = await answeredWith(
      new Response(failingAfter(CUT), { status: 200, headers: JSON_TYPE }),
    );
    expect(error.status).toBe(0);
    expect(isInvalidAnswer(error)).toBe(false);
    expect(navigate).toHaveBeenCalledExactlyOnceWith(['/error', 0], { skipLocationChange: true });
  });

  it('opens the error page for a 500 that does not parse, as status 500', async () => {
    const error = await answeredWith(
      new Response('<html>failed', { status: 500, headers: JSON_TYPE }),
    );
    expect(error.status).toBe(500);
    expect(error.responseStatus).toBeUndefined();
    expect(isInvalidAnswer(error)).toBe(false);
    expect(navigate).toHaveBeenCalledExactlyOnceWith(['/error', 500], { skipLocationChange: true });
  });
});
