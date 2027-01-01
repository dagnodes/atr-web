import { PlatformRoutes } from './configuration';
import { returnPath, signInAddress } from './session-api';

describe('returnPath', () => {
  const routes: PlatformRoutes = { home: '/', signIn: '/sign-in', error: '/error' };

  it.each(['/report/layout', '/report/assets?x=1', '/error/503'])('keeps %s', (path) => {
    expect(returnPath(path, routes)).toBe(path);
  });

  it.each([
    undefined,
    '',
    'report/layout',
    'https://attacker.example/',
    '//attacker.example/',
    '/\\attacker.example/',
    'javascript:alert(1)',
    '/sign-in',
    '/sign-in?returnUrl=/sign-in',
  ])('opens the overview instead of %s', (path) => {
    expect(returnPath(path, routes)).toBe('/');
  });
});

describe('signInAddress', () => {
  const page = { protocol: 'http:', port: '28626' } as Location;

  it("is the page's scheme and port with the session host", () => {
    expect(signInAddress('app.localhost', page)).toBe('http://app.localhost:28626');
    expect(signInAddress('app.localhost', { protocol: 'https:', port: '' } as Location)).toBe(
      'https://app.localhost',
    );
  });

  it.each([undefined, '', 'app.localhost/evil', 'evil.example@app.localhost', 'a b', '-x', 'x:80'])(
    'is undefined for %s',
    (host) => {
      expect(signInAddress(host, page)).toBeUndefined();
    },
  );
});
