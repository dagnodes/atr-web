import { ApiError } from './api-error';
import { Pager } from './pager';

describe('Pager', () => {
  it('walks forward with each next cursor and back with the cursors of the pages shown', () => {
    const pager = new Pager();
    pager.show(pager.first());
    expect(pager.pageNumber()).toBe(1);
    expect(pager.hasPrevious()).toBe(false);
    expect(pager.previous()).toBeUndefined();

    const second = pager.next('c2');
    expect(second).toEqual({ cursor: 'c2', before: [undefined] });
    pager.show(second);
    const third = pager.next('c3');
    expect(third).toEqual({ cursor: 'c3', before: [undefined, 'c2'] });
    pager.show(third);
    expect(pager.pageNumber()).toBe(3);
    expect(pager.hasPrevious()).toBe(true);

    const back = pager.previous();
    expect(back).toEqual(second);
    pager.show(back!);
    expect(pager.previous()).toEqual({ cursor: undefined, before: [] });
  });

  it('stays on the page shown until the page a step names is shown', () => {
    const pager = new Pager();
    pager.next('c2');
    expect(pager.pageNumber()).toBe(1);
    expect(pager.hasPrevious()).toBe(false);
  });

  it('returns to the first page on a reset', () => {
    const pager = new Pager();
    pager.show(pager.next('c2'));
    pager.reset();
    expect(pager.pageNumber()).toBe(1);
    expect(pager.previous()).toBeUndefined();
  });

  const refusal = (status: number, fieldName?: string) =>
    new ApiError(status, {
      errorCode: 'Invalid',
      errors: fieldName ? [{ errorCode: 'Invalid', fieldName, message: 'refused' }] : [],
    });

  it.each([
    ['a 410', true, refusal(410)],
    ['a 410 that names no field', true, new ApiError(410)],
    ['a 400 naming the cursor', true, refusal(400, 'Cursor')],
    ['a 400 naming a field the consumer named', true, refusal(400, 'Snapshot')],
    ['a 400 naming another field', false, refusal(400, 'Limit')],
    ['a 400 naming no field', false, refusal(400)],
    // The field alone is not the refusal: an error envelope under another status says nothing of the walk.
    ['a 200 naming the cursor', false, refusal(200, 'Cursor')],
    ['a 403 naming the cursor', false, refusal(403, 'Cursor')],
    ['a 500 naming the cursor', false, refusal(500, 'Cursor')],
    ['a 200 naming a field the consumer named', false, refusal(200, 'Snapshot')],
    ['a 403 naming a field the consumer named', false, refusal(403, 'Snapshot')],
    ['a 500 naming a field the consumer named', false, refusal(500, 'Snapshot')],
    ['a 429', false, refusal(429)],
    ['an error that is not an ApiError', false, new Error('x')],
  ])('on %s, restarts the walk: %s', (_, restarts, error) => {
    expect(new Pager(['Snapshot']).restarts(error)).toBe(restarts);
  });

  it('reads a field by its name in the contract, in that case', () => {
    expect(new Pager(['Snapshot']).restarts(refusal(400, 'cursor'))).toBe(false);
  });

  it('does not restart for a field its consumer did not name', () => {
    expect(new Pager().restarts(refusal(400, 'Snapshot'))).toBe(false);
  });

  it('does not restart, and does not throw, for a 400 whose errors are no list', () => {
    const error = new ApiError(400, {
      errorCode: 'Invalid',
      errors: 'Cursor',
    } as never);
    expect(new Pager(['Snapshot']).restarts(error)).toBe(false);
  });

  it('restarts for a 400 that names the cursor without a message', () => {
    const error = new ApiError(400, {
      errorCode: 'Invalid',
      errors: [{ errorCode: 'Invalid', fieldName: 'Cursor', message: '' }],
    });
    expect(new Pager().restarts(error)).toBe(true);
  });
});
