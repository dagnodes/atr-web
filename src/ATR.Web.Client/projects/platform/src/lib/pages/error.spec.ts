import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { PLATFORM_TEXTS, PlatformTexts } from '../core/configuration';
import { ErrorPage } from './error';

const GENERAL = 'The request failed. Reload the page to try again.';

describe('ErrorPage', () => {
  async function open(code: string, texts?: PlatformTexts) {
    TestBed.configureTestingModule({
      imports: [ErrorPage],
      providers: [
        provideRouter([]),
        ...(texts ? [{ provide: PLATFORM_TEXTS, useValue: texts }] : []),
      ],
    });
    const fixture = TestBed.createComponent(ErrorPage);
    fixture.componentRef.setInput('code', code);
    await fixture.whenStable();
    const page = fixture.nativeElement as HTMLElement;
    return {
      title: page.querySelector('h2')?.textContent,
      message: page.querySelector('p')?.textContent,
      link: page.querySelector('a'),
    };
  }

  it('says of status 0 that no complete answer arrived, not that the service did not answer', async () => {
    const { title, message } = await open('0');
    expect(title).toBe('No complete response');
    expect(message).toBe('No complete answer arrived from the service.');
  });

  it.each([
    ['404', 'There is no page at this address.'],
    ['500', 'The service failed while answering. The service log holds the details.'],
    ['418', GENERAL],
  ])('says the line of status %s under its number', async (code, line) => {
    const { title, message } = await open(code);
    expect(title).toBe(`Error ${code}`);
    expect(message).toBe(line);
  });

  // The code is a segment of the address: each of these is a property every object inherits.
  it.each(['constructor', '__proto__', 'toString', 'hasOwnProperty'])(
    'says the general line for the code %s',
    async (code) => {
      expect((await open(code)).message).toBe(GENERAL);
    },
  );

  it.each([
    ['0', 'Check that example.service is running.'],
    ['404', 'There is no page at this address.'],
    ['constructor', GENERAL],
  ])(
    "says for %s the application's line, then its own, then the general one",
    async (code, line) => {
      const texts: PlatformTexts = {
        application: 'Example',
        keyPurpose: 'x',
        errors: { '0': 'Check that example.service is running.' },
        homeLink: 'Back to the list',
      };
      const { message, link } = await open(code, texts);
      expect(message).toBe(line);
      expect(link?.textContent).toBe('Back to the list');
    },
  );

  it('links to the home page under a label that names no page of a product', async () => {
    const { link } = await open('404');
    expect(link?.textContent).toBe('Back to the start page');
    expect(link?.getAttribute('href')).toBe('/');
  });
});
