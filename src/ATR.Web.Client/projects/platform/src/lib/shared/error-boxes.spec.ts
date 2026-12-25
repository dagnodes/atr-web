import { HttpErrorResponse, HttpRequest } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ApiError } from '../core/api-error';
import { ErrorList, ListingErrorHandler } from '../core/error-list';
import { ErrorBoxes } from './error-boxes';

describe('ErrorBoxes', () => {
  let list: ErrorList;
  let fixture: ComponentFixture<ErrorBoxes>;

  beforeEach(async () => {
    TestBed.configureTestingModule({ providers: [ListingErrorHandler] });
    list = TestBed.inject(ErrorList);
    fixture = TestBed.createComponent(ErrorBoxes);
    await fixture.whenStable();
  });

  /** A failed read of `path`, answered with `responseStatus` as the service sends it. */
  function fail(path: string, status: number, responseStatus?: unknown): void {
    list.addServerError(
      new HttpRequest('GET', path),
      new HttpErrorResponse({ status, error: responseStatus ? { responseStatus } : null }),
    );
  }

  async function boxes(): Promise<HTMLElement[]> {
    await fixture.whenStable();
    return Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('[role=alert]'));
  }

  const text = (element: Element | null | undefined) =>
    element?.textContent?.replace(/\s+/g, ' ').trim() ?? '';

  it('shows no box without an error', async () => {
    expect(await boxes()).toEqual([]);
  });

  it('shows what development sends: the message, the trace id and the stack trace', async () => {
    fail('/api/overview', 500, {
      errorCode: 'InternalServerError',
      message: 'The sequence has no elements.',
      stackTrace: 'System.InvalidOperationException: The sequence\n   at Reader.Read()',
      meta: { traceId: '00-abc-01' },
    });
    const [box] = await boxes();
    expect(text(box.querySelector('h2'))).toBe('Server error: 500 InternalServerError');
    expect(text(box)).toContain('The sequence has no elements.');
    expect(text(box)).toContain('GET /api/overview');
    expect(text(box)).toContain('trace 00-abc-01');
    expect(box.querySelector('details pre')?.textContent).toContain('at Reader.Read()');
  });

  it('shows what production sends: its general message and the trace id, and no stack trace', async () => {
    fail('/api/overview', 500, {
      errorCode: 'InternalServerError',
      message: 'An unexpected error occurred.',
      meta: { traceId: '00-abc-01' },
    });
    const [box] = await boxes();
    expect(text(box)).toContain('An unexpected error occurred.');
    expect(text(box)).toContain('trace 00-abc-01');
    expect(box.querySelector('details')).toBeNull();
  });

  it('shows each rejected field with its reason, and not the first of them twice', async () => {
    const [limit, severity] = ['limit is a whole number.', 'severity is one of Ok.'];
    fail('/api/reports/layout/records', 400, {
      errorCode: 'InclusiveBetween',
      message: limit,
      errors: [
        { errorCode: 'InclusiveBetween', fieldName: 'Limit', message: limit },
        { errorCode: 'Enum', fieldName: 'Severity', message: severity },
      ],
    });
    const [box] = await boxes();
    expect(Array.from(box.querySelectorAll('li')).map(text)).toEqual([
      `Limit ${limit}`,
      `Severity ${severity}`,
    ]);
    expect(text(box).split(limit)).toHaveLength(2);
  });

  it('says that no complete answer arrived for a request without one', async () => {
    fail('/api/overview', 0);
    const [box] = await boxes();
    expect(text(box.querySelector('h2'))).toBe('Server error: no response');
    expect(text(box)).toContain('No complete answer arrived from the service.');
  });

  it('names the status of an answer that is no envelope', async () => {
    fail('/api/overview', 502);
    expect(text((await boxes())[0])).toContain('The request failed with status 502.');
  });

  // The body is typed by a cast, and a box that cannot be shown would hide the error it is for.
  it('shows an error whose parts have other types than the contract gives them', async () => {
    fail('/api/overview', 500, {
      errorCode: 'X',
      message: 5,
      stackTrace: ['a'],
      errors: [null, { fieldName: 7 }, { fieldName: 'Limit', message: 7 }],
      meta: 'x',
    });
    const [box] = await boxes();
    expect(text(box.querySelector('h2'))).toBe('Server error: 500 X');
    expect(Array.from(box.querySelectorAll('li')).map(text)).toEqual(['Limit']);
    expect(box.querySelector('details')).toBeNull();
  });

  it('shows markup in a message as text', async () => {
    fail('/api/overview', 500, { errorCode: 'X', message: '<img src=x onerror=alert(1)>' });
    const [box] = await boxes();
    expect(box.querySelector('img')).toBeNull();
    expect(text(box)).toContain('<img src=x onerror=alert(1)>');
  });

  it('puts the latest error on top and closes the one whose button is pressed', async () => {
    fail('/api/overview', 500, { errorCode: 'First' });
    fail('/api/overview', 500, { errorCode: 'Second' });
    fail('/api/overview', 500, { errorCode: 'Third' });
    const titles = async () => (await boxes()).map((box) => text(box.querySelector('h2')));
    expect(await titles()).toEqual([
      'Server error: 500 Third',
      'Server error: 500 Second',
      'Server error: 500 First',
    ]);

    (await boxes())[1].querySelector('button')!.click();
    expect(await titles()).toEqual(['Server error: 500 Third', 'Server error: 500 First']);
  });

  it('moves an error that occurs again to the top with its count, and names its last occurrence', async () => {
    const again = (traceId: string) =>
      fail('/api/overview', 500, { errorCode: 'X', message: 'x', meta: { traceId } });
    again('first');
    fail('/api/reports/layout', 500, { errorCode: 'X', message: 'x' });
    again('second');
    const [top, below, ...others] = await boxes();
    expect(others).toEqual([]);
    expect(text(top)).toContain('(2 times)');
    expect(text(top)).toContain('trace second');
    expect(text(below)).toContain('GET /api/reports/layout');

    top.querySelector('button')!.click();
    again('third');
    expect(text((await boxes())[0])).not.toContain('times');
  });

  describe('a client error', () => {
    const FAILURE = 'A part of this page failed. Reload the page to try again.';

    it('has its name, message and stack in development', async () => {
      list.addClientError(new TypeError('x is undefined'), true);
      const [box] = await boxes();
      expect(text(box.querySelector('h2'))).toBe('Client error: TypeError');
      expect(text(box)).toContain('x is undefined');
      expect(box.querySelector('details pre')?.textContent).toContain('TypeError');
    });

    it('has a general line in production', async () => {
      list.addClientError(new TypeError('x is undefined'), false);
      const [box] = await boxes();
      expect(text(box.querySelector('h2'))).toBe('Client error: unexpected failure');
      expect(text(box)).toContain(FAILURE);
      expect(text(box)).not.toContain('x is undefined');
      expect(box.querySelector('details')).toBeNull();
    });

    // A list that changed with each one would cause the next check of a template that throws on every check.
    it('leaves the list as it is while the same error is listed', () => {
      list.addClientError(new TypeError('x is undefined'), true);
      const listed = list.errors();
      list.addClientError(new TypeError('x is undefined'), true);
      expect(list.errors()).toBe(listed);
    });

    it('is no failed request, which the interceptor has decided on', () => {
      const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
      const handler = TestBed.inject(ListingErrorHandler);
      handler.handleError(new ApiError(404));
      handler.handleError(new HttpErrorResponse({ status: 500 }));
      expect(list.errors()).toEqual([]);
      handler.handleError('a thrown string');
      expect(list.errors().map((error) => error.message)).toEqual(['a thrown string']);
      log.mockRestore();
    });
  });
});
