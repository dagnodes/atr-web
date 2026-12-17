import { relativeTime } from './time';

describe('relativeTime', () => {
  const at = '2026-11-05T12:00:00Z';
  const base = Date.parse(at);

  it.each([
    [-5_000, 'just now'],
    [59_000, 'just now'],
    [5 * 60_000, '5 min ago'],
    [3 * 3_600_000, '3 h ago'],
    [3 * 86_400_000, '3 d ago'],
  ])('reads %i ms later as %s', (offset, text) => {
    expect(relativeTime(at, base + offset)).toBe(text);
  });
});
