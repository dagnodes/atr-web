import { returnPath } from './session-api';

describe('returnPath', () => {
  it.each(['/report/layout', '/report/assets?x=1', '/error/503'])('keeps %s', (path) => {
    expect(returnPath(path)).toBe(path);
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
    expect(returnPath(path)).toBe('/');
  });
});
