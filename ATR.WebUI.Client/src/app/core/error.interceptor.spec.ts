import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { errorInterceptor } from './error.interceptor';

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

  it.each([400, 404, 410])('leaves a %i to the page', async (status) => {
    const error = await fail(status);
    expect(navigate).not.toHaveBeenCalled();
    expect((error as { status: number }).status).toBe(status);
  });

  it('passes a success through', async () => {
    const pending = firstValueFrom(http.get('/api/overview'));
    backend.expectOne('/api/overview').flush({ result: { reports: [] } });
    await expect(pending).resolves.toEqual({ result: { reports: [] } });
    expect(navigate).not.toHaveBeenCalled();
  });
});
