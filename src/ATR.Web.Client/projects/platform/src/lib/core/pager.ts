import { computed, signal } from '@angular/core';
import { ApiError } from './api-error';

/** A page's place in a walk: the cursor it is read with, and the cursors of the pages before it. */
export interface PagePosition {
  /** Undefined for the first page, which is read without a cursor. */
  readonly cursor: string | undefined;
  readonly before: readonly (string | undefined)[];
}

/** The cursor's name in the errors of a refused request. */
const CURSOR_FIELD = 'cursor';

const FIRST_PAGE: PagePosition = { cursor: undefined, before: [] };

/**
 * A walk over a paged list of the paging contract: forward with the `nextCursor` of the page shown, back with the
 * cursor each page shown before it was read with, which reads that page again.
 *
 * The pager sends no request. Its consumer reads the page at the position `first`, `next` or `previous` returns and
 * calls `show` once that page is shown, so a read that is refused or still on its way leaves the walk where it was.
 * A refusal that `restarts` names is the consumer's to answer by reading the first page again.
 */
export class Pager {
  private readonly shown = signal<PagePosition>(FIRST_PAGE);

  /** The number of the page shown, from 1. */
  readonly pageNumber = computed(() => this.shown().before.length + 1);

  /** True when a page was shown before the one shown, so `previous` has a page to read. */
  readonly hasPrevious = computed(() => this.shown().before.length > 0);

  /**
   * @param restartFields the request fields besides `cursor` whose refusal restarts the walk, such as a parameter
   * that pins the list the cursors walk.
   */
  constructor(private readonly restartFields: readonly string[] = []) {}

  /** The position of the first page. */
  first(): PagePosition {
    return FIRST_PAGE;
  }

  /** The position of the page after the one shown, read with the shown page's `nextCursor`. */
  next(nextCursor: string): PagePosition {
    const shown = this.shown();
    return { cursor: nextCursor, before: [...shown.before, shown.cursor] };
  }

  /** The position of the page before the one shown; undefined on the first page. */
  previous(): PagePosition | undefined {
    const { before } = this.shown();
    return before.length === 0
      ? undefined
      : { cursor: before[before.length - 1], before: before.slice(0, -1) };
  }

  /** Moves the walk to the page at `position`, once that page is shown. */
  show(position: PagePosition): void {
    this.shown.set(position);
  }

  /** Returns the walk to its first page, for a list that is shown anew. */
  reset(): void {
    this.shown.set(FIRST_PAGE);
  }

  /**
   * True when the service refused a page in a way that only the first page answers: a 410, since the list the cursor
   * walked is gone, or a 400 whose errors name `cursor` or one of `restartFields`. The same field named under another
   * status is not that refusal: an error envelope under a 200 or a 403 says nothing of the cursor's walk.
   */
  restarts(error: unknown): boolean {
    if (!(error instanceof ApiError)) {
      return false;
    }
    return (
      error.status === 410 ||
      (error.status === 400 &&
        [CURSOR_FIELD, ...this.restartFields].some((field) => error.namesField(field)))
    );
  }
}
