import {
  HttpClient,
  HttpErrorResponse,
  HttpHeaders,
  provideHttpClient,
} from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom } from 'rxjs';
import { createSession } from '../../api/functions';
import { CreateSessionResponse } from '../../api/models';
import {
  ApiError,
  SERVICE_BUSY,
  THROTTLED,
  getLatestNotice,
  hasUnexpiredWait,
  isInvalidAnswer,
  isServiceBusy,
  isServiceBusyResponse,
  isThrottled,
  toRefusal,
  unwrap,
} from './api-error';

describe('unwrap', () => {
  let http: HttpClient;
  let backend: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpClient);
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  const call = () =>
    firstValueFrom(
      createSession(http, '', { body: { apiKey: 'atr.0a1b2c3d.k' } }).pipe(
        unwrap<CreateSessionResponse>(),
      ),
    );

  it('returns the result of a success envelope', async () => {
    const pending = call();
    const result = { expiresAt: '2027-03-12T10:00:00Z' };
    backend.expectOne('/api/session').flush({ result });
    await expect(pending).resolves.toEqual(result);
  });

  it('throws an ApiError holding the responseStatus of an error envelope', async () => {
    const pending = call();
    backend.expectOne('/api/session').flush(
      {
        responseStatus: {
          errorCode: 'ValidationException',
          message: 'One or more request parameters are invalid.',
          errors: [
            {
              errorCode: 'NotEmpty',
              fieldName: 'apiKey',
              message: 'the key is missing',
            },
          ],
        },
      },
      { status: 400, statusText: 'Bad Request' },
    );
    const error = await pending.catch((thrown: unknown) => thrown);
    expect(error).toBeInstanceOf(ApiError);
    const apiError = error as ApiError;
    expect(apiError.status).toBe(400);
    expect(apiError.responseStatus?.errorCode).toBe('ValidationException');
    expect(apiError.fieldError('apiKey')).toBe('the key is missing');
    expect(apiError.fieldError('cursor')).toBeUndefined();
    expect(apiError.namesField('apiKey')).toBe(true);
    expect(apiError.namesField('cursor')).toBe(false);
  });

  it('throws an ApiError with status 0 and no responseStatus when no response arrives', async () => {
    const pending = call();
    backend
      .expectOne('/api/session')
      .error(new ProgressEvent('error'), { status: 0, statusText: '' });
    const error = (await pending.catch((thrown: unknown) => thrown)) as ApiError;
    expect(error).toBeInstanceOf(ApiError);
    expect(error.status).toBe(0);
    expect(error.responseStatus).toBeUndefined();
  });

  it('keeps the status of an error whose body is not an envelope', async () => {
    const pending = call();
    backend
      .expectOne('/api/session')
      .flush('<html>bad gateway</html>', { status: 502, statusText: 'Bad Gateway' });
    const error = (await pending.catch((thrown: unknown) => thrown)) as ApiError;
    expect(error.status).toBe(502);
    expect(error.responseStatus).toBeUndefined();
  });

  it('throws an ApiError holding the responseStatus of a 2xx that carries it beside a result', async () => {
    const pending = call();
    backend.expectOne('/api/session').flush({
      result: { expiresAt: '2027-03-12T10:00:00Z' },
      responseStatus: { errorCode: 'Conflict', message: 'the session was not created' },
    });
    const error = (await pending.catch((thrown: unknown) => thrown)) as ApiError;
    expect(error).toBeInstanceOf(ApiError);
    expect(error.status).toBe(200);
    expect(error.responseStatus?.errorCode).toBe('Conflict');
    expect(error.message).toBe('the session was not created');
  });

  it('refuses a 2xx with a result and a responseStatus that is not one, and keeps the status alone', async () => {
    const pending = call();
    backend
      .expectOne('/api/session')
      .flush({ result: { expiresAt: '2027-03-12T10:00:00Z' }, responseStatus: { message: 'x' } });
    const error = (await pending.catch((thrown: unknown) => thrown)) as ApiError;
    expect(error).toBeInstanceOf(ApiError);
    expect(error.status).toBe(200);
    expect(error.responseStatus).toBeUndefined();
  });

  it('takes a null responseStatus beside the result as no error', async () => {
    const pending = call();
    const result = { expiresAt: '2027-03-12T10:00:00Z' };
    backend.expectOne('/api/session').flush({ result, responseStatus: null });
    await expect(pending).resolves.toEqual(result);
  });

  // The body is typed by a cast: where a message is no string, the error still carries its status, by which a page
  // tells a 429 and a failed 2xx from the rest.
  it.each([[5], [['refused']], [{ text: 'refused' }], [true]])(
    'keeps the status of a 429 whose message is %j',
    async (message) => {
      const pending = call();
      backend
        .expectOne('/api/session')
        .flush(
          { responseStatus: { errorCode: 'QuotaExceeded', message } },
          { status: 429, statusText: 'Too Many Requests' },
        );
      const error = (await pending.catch((thrown: unknown) => thrown)) as ApiError;
      expect(error).toBeInstanceOf(ApiError);
      expect(isThrottled(error)).toBe(true);
      expect(error.responseStatus?.errorCode).toBe('QuotaExceeded');
      expect(error.serviceMessage).toBeUndefined();
      expect(error.message).toBe('The request failed with status 429.');
    },
  );

  it('keeps the status of a 200 that carries an error whose message is no string', async () => {
    const pending = call();
    backend.expectOne('/api/session').flush({
      result: { expiresAt: '2027-03-12T10:00:00Z' },
      responseStatus: { errorCode: 'Conflict', message: ['x'] },
    });
    const error = (await pending.catch((thrown: unknown) => thrown)) as ApiError;
    expect(error).toBeInstanceOf(ApiError);
    expect(isInvalidAnswer(error)).toBe(true);
  });

  it.each([
    ['5', 5],
    ['0', 0],
    ['120', 120],
    ['Wed, 21 Oct 2026 07:28:00 GMT', undefined],
    ['5.5', undefined],
    ['-5', undefined],
    ['', undefined],
  ])('keeps a Retry-After of %j as %j seconds', async (header, seconds) => {
    const pending = call();
    backend
      .expectOne('/api/session')
      .flush(
        { responseStatus: { errorCode: 'ServiceBusy' } },
        { status: 503, statusText: 'Service Unavailable', headers: { 'Retry-After': header } },
      );
    const error = (await pending.catch((thrown: unknown) => thrown)) as ApiError;
    expect(error.retryAfterSeconds).toBe(seconds);
  });

  it('has no Retry-After for an answer without the header', async () => {
    const pending = call();
    backend
      .expectOne('/api/session')
      .flush(
        { responseStatus: { errorCode: 'ServiceBusy' } },
        { status: 503, statusText: 'Service Unavailable' },
      );
    const error = (await pending.catch((thrown: unknown) => thrown)) as ApiError;
    expect(error.retryAfterSeconds).toBeUndefined();
  });

  it('throws an ApiError for a 200 without a result', async () => {
    const pending = call();
    backend.expectOne('/api/session').flush({});
    const error = (await pending.catch((thrown: unknown) => thrown)) as ApiError;
    expect(error).toBeInstanceOf(ApiError);
    expect(error.status).toBe(200);
  });
});

describe('ApiError', () => {
  it("takes the service's message as its own, without the white space around it", () => {
    const error = new ApiError(403, { errorCode: 'Forbidden', message: ' refused\n' });
    expect(error.message).toBe('refused');
    expect(error.serviceMessage).toBe('refused');
  });

  // Errors that are no list of objects name no field: a list is searched, and `find` of another value would throw.
  it.each([['cursor'], [5], [{ fieldName: 'cursor' }], [[null, 'cursor', 5]], [null], [undefined]])(
    'names no field where the errors are %j',
    (errors) => {
      const error = new ApiError(400, { errorCode: 'ValidationException', errors } as never);
      expect(error.namesField('cursor')).toBe(false);
      expect(error.fieldError('cursor')).toBeUndefined();
    },
  );

  it('names the field of an error that stands beside values that are no error', () => {
    const errors = [null, 5, { errorCode: 'Invalid', fieldName: 'cursor', message: 'refused' }];
    const error = new ApiError(400, { errorCode: 'ValidationException', errors } as never);
    expect(error.namesField('cursor')).toBe(true);
    expect(error.fieldError('cursor')).toBe('refused');
  });

  it('gives no message for a field whose message is no string', () => {
    const errors = [{ errorCode: 'Invalid', fieldName: 'cursor', message: 5 }];
    const error = new ApiError(400, { errorCode: 'ValidationException', errors } as never);
    expect(error.namesField('cursor')).toBe(true);
    expect(error.fieldError('cursor')).toBeUndefined();
  });

  // A page shows the message as its line, and a line that is empty is no line.
  it.each([
    ['no responseStatus', undefined],
    ['no message', { errorCode: 'Forbidden' }],
    ['a null message', { errorCode: 'Forbidden', message: null }],
    ['an empty message', { errorCode: 'Forbidden', message: '' }],
    ['a message of white space', { errorCode: 'Forbidden', message: ' \t\n' }],
    ['a number as its message', { errorCode: 'Forbidden', message: 5 }],
    ['a list as its message', { errorCode: 'Forbidden', message: ['refused'] }],
    ['an object as its message', { errorCode: 'Forbidden', message: { text: 'refused' } }],
  ])('names the status where the service gave %s', (_, responseStatus) => {
    const error = new ApiError(403, responseStatus as never);
    expect(error.message).toBe('The request failed with status 403.');
    expect(error.serviceMessage).toBeUndefined();
    expect(error.responseStatus).toBe(responseStatus);
  });
});

describe('isInvalidAnswer', () => {
  it.each([200, 201, 204, 299])('is true for an ApiError of status %i', (status) => {
    expect(isInvalidAnswer(new ApiError(status))).toBe(true);
  });

  it('is true for a 2xx whose envelope carried an error with a message', () => {
    expect(isInvalidAnswer(new ApiError(200, { errorCode: 'Conflict', message: 'x' }))).toBe(true);
  });

  it.each([0, 199, 300, 400, 404, 429, 500])('is false for an ApiError of status %i', (status) => {
    expect(isInvalidAnswer(new ApiError(status))).toBe(false);
  });

  it('is false for an error that is not an ApiError', () => {
    expect(isInvalidAnswer(new Error('x'))).toBe(false);
    expect(isInvalidAnswer({ status: 200 })).toBe(false);
  });
});

describe('isServiceBusy', () => {
  const busy = { errorCode: 'ServiceBusy', message: 'busy' };

  it('is true for a 503 with the code of a busy service', () => {
    expect(isServiceBusy(new ApiError(503, busy))).toBe(true);
  });

  it.each([
    [
      'a 503 of a snapshot that cannot be read',
      new ApiError(503, { errorCode: 'SnapshotUnavailable' }),
    ],
    ['a 503 without an envelope', new ApiError(503)],
    ['a 503 whose code differs by its case', new ApiError(503, { errorCode: 'servicebusy' })],
    ['the code under another status', new ApiError(500, busy)],
    ['the code under a 429', new ApiError(429, busy)],
    ['an error that is no ApiError', new Error('ServiceBusy')],
  ])('is false for %s', (_, error) => {
    expect(isServiceBusy(error)).toBe(false);
  });

  const response = (status: number, body: unknown) =>
    new HttpErrorResponse({ status, error: body, headers: new HttpHeaders() });

  it('reads the same answer as an interceptor sees it', () => {
    expect(isServiceBusyResponse(response(503, { responseStatus: busy }))).toBe(true);
  });

  it.each([
    ['another code', response(503, { responseStatus: { errorCode: 'SnapshotUnavailable' } })],
    ['no envelope', response(503, 'Service Unavailable')],
    ['no body', response(503, null)],
    ['a code that is no string', response(503, { responseStatus: { errorCode: 5 } })],
    ['another status', response(500, { responseStatus: busy })],
  ])('is false for a response with %s', (_, error) => {
    expect(isServiceBusyResponse(error)).toBe(false);
  });
});

describe('a refusal a page waits out', () => {
  const busy = (retryAfterSeconds?: number) =>
    new ApiError(503, { errorCode: 'ServiceBusy' }, retryAfterSeconds);

  it("is the busy service's, with its notice and the end of its Retry-After on the elapsed clock", () => {
    expect(toRefusal(busy(5), 1_000)).toMatchObject({ notice: SERVICE_BUSY, retryAt: 6_000 });
    expect(toRefusal(busy(), 1_000)).toMatchObject({ notice: SERVICE_BUSY, retryAt: 1_000 });
  });

  it('says of a busy service that the page will retry, without naming a refresh it may skip', () => {
    expect(SERVICE_BUSY).toBe('The service is busy. This page will retry automatically.');
  });

  it("is the quota's, with its notice and no wait, whatever its Retry-After", () => {
    const refusal = toRefusal(new ApiError(429, undefined, 30), 1_000);
    expect(refusal).toMatchObject({ notice: THROTTLED });
    expect(refusal?.retryAt).toBeUndefined();
  });

  it('is none for an error that is a failure of the request', () => {
    expect(
      toRefusal(new ApiError(503, { errorCode: 'SnapshotUnavailable' }, 30), 0),
    ).toBeUndefined();
    expect(toRefusal(new ApiError(500), 0)).toBeUndefined();
    expect(toRefusal(new Error('x'), 0)).toBeUndefined();
  });

  it('shows the notice of the refusal that arrived last, whatever the order they are named in', () => {
    const quota = toRefusal(new ApiError(429), 0);
    const service = toRefusal(busy(5), 0);
    expect(getLatestNotice(quota, service)).toBe(SERVICE_BUSY);
    expect(getLatestNotice(service, quota)).toBe(SERVICE_BUSY);
    expect(getLatestNotice(quota, undefined)).toBe(THROTTLED);
    expect(getLatestNotice(undefined, undefined)).toBeUndefined();
    // Two refusals that arrive at one reading of the clock still have an order.
    const later = toRefusal(new ApiError(429), 0);
    expect(getLatestNotice(service, later)).toBe(THROTTLED);
  });

  it('has a wait until the last Retry-After of the refusals held has passed', () => {
    const short = toRefusal(busy(5), 0);
    const long = toRefusal(busy(3600), 0);
    const quota = toRefusal(new ApiError(429), 0);
    expect(hasUnexpiredWait(4_999, short)).toBe(true);
    expect(hasUnexpiredWait(5_000, short)).toBe(false);
    expect(hasUnexpiredWait(5_000, short, long)).toBe(true);
    expect(hasUnexpiredWait(5_000, long, short)).toBe(true);
    expect(hasUnexpiredWait(3_600_000, short, long)).toBe(false);
    // A 429 has no wait of its own, and takes none from the refusal beside it.
    expect(hasUnexpiredWait(0, quota)).toBe(false);
    expect(hasUnexpiredWait(4_999, quota, short)).toBe(true);
    expect(hasUnexpiredWait(0)).toBe(false);
    expect(hasUnexpiredWait(0, undefined)).toBe(false);
  });
});
