import { ErrorHandler } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ErrorList, ErrorPage, PLATFORM_TEXTS } from '@dagnodes/atr-web-platform';
import { appConfig } from './app.config';

/** ATR Web Eye's texts on the platform's error page, under the providers the application starts with. */
describe('appConfig', () => {
  async function errorPage(code: string) {
    TestBed.configureTestingModule({ providers: appConfig.providers });
    const fixture = TestBed.createComponent(ErrorPage);
    fixture.componentRef.setInput('code', code);
    await fixture.whenStable();
    return fixture.nativeElement as HTMLElement;
  }

  it('says of status 0 that no complete answer arrived, and which unit to check', async () => {
    const page = await errorPage('0');
    expect(page.querySelector('h2')?.textContent).toBe('No complete response');
    expect(page.querySelector('p')?.textContent).toBe(
      'No complete answer arrived from the service. Check that atr-web-eye is running.',
    );
  });

  it('says of a 503 that the snapshot could not be read', async () => {
    const page = await errorPage('503');
    expect(page.querySelector('p')?.textContent).toContain(
      'The report snapshot could not be read.',
    );
  });

  it('names the application where the key page says at which address to open it', () => {
    TestBed.configureTestingModule({ providers: appConfig.providers });
    expect(TestBed.inject(PLATFORM_TEXTS).application).toBe('ATR Web Eye');
  });

  it("lists an uncaught exception of the client's own code", () => {
    TestBed.configureTestingModule({ providers: appConfig.providers });
    const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    TestBed.inject(ErrorHandler).handleError(new TypeError('x is undefined'));
    expect(
      TestBed.inject(ErrorList)
        .errors()
        .map((error) => error.message),
    ).toEqual(['x is undefined']);
    expect(log).toHaveBeenCalledOnce();
    log.mockRestore();
  });

  it('links back to the overview, by its name', async () => {
    const link = (await errorPage('404')).querySelector('a');
    expect(link?.textContent).toBe('Back to the overview');
    expect(link?.getAttribute('href')).toBe('/');
  });
});
