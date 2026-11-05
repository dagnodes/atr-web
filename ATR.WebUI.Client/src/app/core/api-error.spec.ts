import { HttpClient, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom } from 'rxjs';
import { ApiConfiguration } from '../../api/api-configuration';
import { getAtrReport } from '../../api/functions';
import { GetAtrReportResponse } from '../../api/models';
import { ApiError, unwrap } from './api-error';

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
      getAtrReport(http, TestBed.inject(ApiConfiguration).rootUrl, { report: 'layout' }).pipe(
        unwrap<GetAtrReportResponse>(),
      ),
    );

  it('returns the result of a success envelope', async () => {
    const pending = call();
    const result = { report: { name: 'layout', kind: 'records', verdict: 'clean' } };
    backend.expectOne('/api/reports/layout').flush({ result });
    await expect(pending).resolves.toEqual(result);
  });

  it('throws an ApiError holding the responseStatus of an error envelope', async () => {
    const pending = call();
    backend.expectOne('/api/reports/layout').flush(
      {
        responseStatus: {
          errorCode: 'ValidationException',
          message: 'One or more request parameters are invalid.',
          errors: [
            {
              errorCode: 'InvalidCursor',
              fieldName: 'cursor',
              message: 'start from the first page',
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
    expect(apiError.fieldError('cursor')).toBe('start from the first page');
    expect(apiError.fieldError('limit')).toBeUndefined();
  });

  it('throws an ApiError with status 0 and no responseStatus when no response arrives', async () => {
    const pending = call();
    backend
      .expectOne('/api/reports/layout')
      .error(new ProgressEvent('error'), { status: 0, statusText: '' });
    const error = (await pending.catch((thrown: unknown) => thrown)) as ApiError;
    expect(error).toBeInstanceOf(ApiError);
    expect(error.status).toBe(0);
    expect(error.responseStatus).toBeUndefined();
  });

  it('keeps the status of an error whose body is not an envelope', async () => {
    const pending = call();
    backend
      .expectOne('/api/reports/layout')
      .flush('<html>bad gateway</html>', { status: 502, statusText: 'Bad Gateway' });
    const error = (await pending.catch((thrown: unknown) => thrown)) as ApiError;
    expect(error.status).toBe(502);
    expect(error.responseStatus).toBeUndefined();
  });

  it('throws an ApiError for a 200 without a result', async () => {
    const pending = call();
    backend.expectOne('/api/reports/layout').flush({});
    const error = (await pending.catch((thrown: unknown) => thrown)) as ApiError;
    expect(error).toBeInstanceOf(ApiError);
    expect(error.status).toBe(200);
  });
});
