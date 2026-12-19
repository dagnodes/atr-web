import { ownValue } from './own';

describe('ownValue', () => {
  const record: Record<string, string> = { clean: 'Clean', empty: '' };

  it('returns the value of a key the record holds, an empty one too', () => {
    expect(ownValue(record, 'clean')).toBe('Clean');
    expect(ownValue(record, 'empty')).toBe('');
  });

  it.each(['constructor', '__proto__', 'toString', 'hasOwnProperty', 'valueOf', 'other', ''])(
    'returns undefined for %s, which the record does not hold',
    (key) => {
      expect(ownValue(record, key)).toBeUndefined();
    },
  );

  // An answer outside the contract can hold another value where a token belongs, and JavaScript reads an array of
  // one string, or a number, as the property key it converts to.
  it.each([[['clean']], [0], [null], [undefined], [{ toString: () => 'clean' }]])(
    'returns undefined for the key %j, which is not a string',
    (key) => {
      const numbered: Record<string, string> = {
        ...record,
        '0': 'zero',
        null: 'n',
        undefined: 'u',
      };
      expect(ownValue(numbered, key as unknown as string)).toBeUndefined();
    },
  );

  it('returns undefined for a key of the prototype alone', () => {
    const inherited = Object.create({ clean: 'Clean' }) as Record<string, string>;
    expect(ownValue(inherited, 'clean')).toBeUndefined();
  });
});
